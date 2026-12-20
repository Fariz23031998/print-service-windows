using System.Text.Json;
using PrintService.BarTender;
using PrintService.Config;
using PrintService.Gateway;
using PrintService.Printing;
using PrintService.Templates;
using Xunit;

namespace PrintService.Tests;

public class BarTenderIntegrationTests
{
    [Fact]
    public void DataFlattener_flattens_scalars_nested_objects_and_skips_arrays()
    {
        using var doc = JsonDocument.Parse("""
        {
          "name": "Green Tea",
          "price": 15000.5,
          "active": true,
          "archived": false,
          "old_price": null,
          "meta": {
            "shelf": "A-12",
            "weight": 250
          },
          "tags": ["promo", "hot"]
        }
        """);

        var values = DataFlattener.Flatten(doc.RootElement);

        Assert.Equal("Green Tea", values["name"]);
        Assert.Equal("Green Tea", values["NAME"]); // case-insensitive
        Assert.Equal("15000.5", values["price"]);
        Assert.Equal("true", values["active"]);
        Assert.Equal("false", values["archived"]);
        Assert.Equal("", values["old_price"]);
        Assert.Equal("A-12", values["meta.shelf"]);
        Assert.Equal("250", values["meta.weight"]);
        Assert.False(values.ContainsKey("tags"));
    }

    [Fact]
    public void DataFlattener_handles_non_object_elements()
    {
        Assert.Empty(DataFlattener.Flatten(default));
        using var arr = JsonDocument.Parse("[1, 2, 3]");
        Assert.Empty(DataFlattener.Flatten(arr.RootElement));
    }

    [Fact]
    public void DocumentResolver_uses_fallback_order_and_appends_extension()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "bt-doc-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var jobDocPath = Path.Combine(tempDir, "JobDoc.btw");
            var defaultDocPath = Path.Combine(tempDir, "DefaultDoc.btw");
            var templateDocPath = Path.Combine(tempDir, "tpl-1.btw");
            File.WriteAllText(jobDocPath, "btw");
            File.WriteAllText(defaultDocPath, "btw");
            File.WriteAllText(templateDocPath, "btw");

            Assert.Equal(
                jobDocPath,
                BarTenderDocumentResolver.ResolveDocumentPath(tempDir, "JobDoc.btw", "DefaultDoc.btw", "tpl-1"));
            Assert.Equal(
                jobDocPath,
                BarTenderDocumentResolver.ResolveDocumentPath(tempDir, "JobDoc", "DefaultDoc.btw", "tpl-1"));
            Assert.Equal(
                defaultDocPath,
                BarTenderDocumentResolver.ResolveDocumentPath(tempDir, null, "DefaultDoc.btw", "tpl-1"));
            Assert.Equal(
                templateDocPath,
                BarTenderDocumentResolver.ResolveDocumentPath(tempDir, "", "", "tpl-1"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void DocumentResolver_blocks_folder_escape_and_invalid_extensions()
    {
        var outerDir = Path.Combine(Path.GetTempPath(), "bt-escape-" + Guid.NewGuid().ToString("N"));
        var innerDir = Path.Combine(outerDir, "docs");
        Directory.CreateDirectory(innerDir);
        var secretBtw = Path.Combine(outerDir, "outside.btw");
        File.WriteAllText(secretBtw, "btw");
        try
        {
            Assert.Throws<InvalidOperationException>(() =>
                BarTenderDocumentResolver.ResolveDocumentPath(innerDir, @"..\outside.btw", null, null));

            Assert.Throws<InvalidOperationException>(() =>
                BarTenderDocumentResolver.ResolveDocumentPath(innerDir, secretBtw, null, null));

            Assert.Throws<InvalidOperationException>(() =>
                BarTenderDocumentResolver.ResolveDocumentPath(innerDir, "script.exe", null, null));

            Assert.Throws<FileNotFoundException>(() =>
                BarTenderDocumentResolver.ResolveDocumentPath(innerDir, "missing.btw", null, null));
        }
        finally
        {
            Directory.Delete(outerDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("label", "bartender", false, true)]
    [InlineData("label", null, true, true)]
    [InlineData("label", null, false, false)]
    [InlineData("receipt", "bartender", true, false)]
    [InlineData("invoice", "bartender", true, false)]
    public void ShouldUseBarTender_routes_only_labels_in_bartender_mode(
        string kind,
        string? jobEngine,
        bool settingEnabled,
        bool expected)
    {
        var job = new PrintJob { Id = "1", Kind = kind, Engine = jobEngine };
        var settings = new AppSettings
        {
            BarTender = new BarTenderSettings { Enabled = settingEnabled },
        };

        Assert.Equal(expected, PrintJobProcessor.ShouldUseBarTender(job, settings));
    }

    [Fact]
    public async Task PrintJobProcessor_routes_bartender_job_to_mock_engine()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "bt-proc-" + Guid.NewGuid().ToString("N"));
        var docsDir = Path.Combine(tempDir, "docs");
        var previewDir = Path.Combine(tempDir, "preview");
        Directory.CreateDirectory(docsDir);
        var docFile = Path.Combine(docsDir, "PriceTag.btw");
        File.WriteAllText(docFile, "btw");

        var fakeBt = new FakeBarTenderEngine();
        fakeBt.Expressions["price_main"] = "{{numberPart price 0 -3}}";
        fakeBt.Expressions["price_tail"] = "{{numberPart price -3}}";
        fakeBt.Expressions["price_fmt"] = "{{formatNumber price \"#,##0.00\"}} & co";
        fakeBt.Expressions["name"] = "{{formatNumber price}}";
        var store = new SettingsStore();
        store.SetInMemory(new AppSettings
        {
            PreviewOnly = true,
            PreviewFolder = previewDir,
            BarTender = new BarTenderSettings
            {
                Enabled = true,
                DocumentsFolder = docsDir,
                DefaultDocument = "PriceTag.btw",
            },
        });
        var templates = new TemplateStore();
        await using var processor = new PrintJobProcessor(
            store,
            templates,
            new SynchronizationContext(),
            fakeBt);

        var tcs = new TaskCompletionSource<(bool Ok, string? Error)>();
        processor.JobFinished += (_, ok, err) => tcs.TrySetResult((ok, err));
        processor.Start(warmUpHtml: false);

        using var jsonDoc = JsonDocument.Parse("""{"name":"Espresso","price":"22000","barcode":"478001"}""");
        processor.Enqueue(new PrintJob
        {
            Id = "job-bt-1",
            Kind = "label",
            Engine = "bartender",
            Document = "PriceTag.btw",
            PrinterName = "Labels",
            Copies = 2,
            Data = jsonDoc.RootElement.Clone(),
        });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var finished = await tcs.Task.WaitAsync(timeout.Token);

        Assert.True(finished.Ok, finished.Error);
        Assert.Single(fakeBt.Previews);
        Assert.Equal(docFile, fakeBt.Previews[0].DocumentPath);
        Assert.Equal(Path.Combine(previewDir, "label-job-bt-1.png"), fakeBt.Previews[0].OutputPath);
        Assert.Equal("Espresso", fakeBt.Previews[0].Values["name"]);
        Assert.Equal("22000", fakeBt.Previews[0].Values["price"]);
        Assert.Equal("478001", fakeBt.Previews[0].Values["barcode"]);
        Assert.Equal("22", fakeBt.Previews[0].Values["price_main"]);
        Assert.Equal("000", fakeBt.Previews[0].Values["price_tail"]);
        Assert.Equal("22,000.00 & co", fakeBt.Previews[0].Values["price_fmt"]);
        Assert.Empty(fakeBt.Prints); // PreviewOnly = true

        Directory.Delete(tempDir, recursive: true);
    }

    [Fact]
    public void SettingsStore_round_trips_bartender_settings()
    {
        var original = new AppSettings
        {
            ServerUrl = "ws://localhost:8000/print-gateway/ws",
            Token = "secret",
            BarTender = new BarTenderSettings
            {
                Enabled = true,
                DocumentsFolder = @"C:\Labels",
                DefaultDocument = "Shelf.btw",
            },
        };

        var cloned = original.Clone();
        Assert.True(cloned.BarTender.Enabled);
        Assert.Equal(@"C:\Labels", cloned.BarTender.DocumentsFolder);
        Assert.Equal("Shelf.btw", cloned.BarTender.DefaultDocument);

        var (engine, info) = cloned.EngineInfo(new BarTenderInfo
        {
            Version = "11.3",
            Documents = [new BarTenderDocument { Name = "Shelf.btw", DataSources = ["name", "price"] }],
        });
        Assert.Equal("bartender", engine);
        Assert.NotNull(info);
        Assert.Equal("11.3", info!.Version);
        Assert.Single(info.Documents);
    }

    [Fact]
    public async Task BarTenderEngine_host_ipc_inspects_or_reports_clear_error()
    {
        await using var engine = new BarTenderEngine();
        var hasSdk = Directory.Exists(@"C:\Program Files\Seagull")
            && Directory.GetFiles(@"C:\Program Files\Seagull", "Seagull.BarTender.Print.dll", SearchOption.AllDirectories).Length > 0;

        if (hasSdk)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "bt-ipc-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var inspection = await engine.InspectAsync(tempDir);
                Assert.False(string.IsNullOrWhiteSpace(inspection.Version));
                Assert.Empty(inspection.Documents);
            }
            finally
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
        else
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.InspectAsync(null));
            Assert.Contains("BarTender", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class FakeBarTenderEngine : IBarTenderEngine
    {
        public List<(string DocumentPath, string WindowsPrinter, int Copies, Dictionary<string, string> Values)> Prints { get; } = [];
        public List<(string DocumentPath, string OutputPath, int Dpi, Dictionary<string, string> Values)> Previews { get; } = [];

        public Dictionary<string, string> Expressions { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<BarTenderInspection> InspectAsync(string? documentsFolder, CancellationToken cancellationToken = default)
            => Task.FromResult(new BarTenderInspection("11.3", []));

        public Task<IReadOnlyDictionary<string, string>> GetExpressionsAsync(
            string documentPath,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<string, string>>(Expressions);

        public Task PrintAsync(
            string documentPath,
            string windowsPrinter,
            int copies,
            IReadOnlyDictionary<string, string> values,
            CancellationToken cancellationToken = default)
        {
            Prints.Add((documentPath, windowsPrinter, copies, new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase)));
            return Task.CompletedTask;
        }

        public Task ExportPreviewAsync(
            string documentPath,
            string outputPngPath,
            int dpi,
            IReadOnlyDictionary<string, string> values,
            CancellationToken cancellationToken = default)
        {
            Previews.Add((documentPath, outputPngPath, dpi, new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase)));
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
