param([string[]] $Files)
Add-Type -Path "C:\Program Files\Seagull\BarTender 2022\Seagull.BarTender.Print.dll"
$e = New-Object Seagull.BarTender.Print.Engine($true)
try {
    foreach ($f in $Files) {
        try {
            $d = $e.Documents.Open($f)
            $names = ($d.SubStrings | ForEach-Object { $_.Name }) -join ','
            "$f => [$names]"
            $d.Close([Seagull.BarTender.Print.SaveOptions]::DoNotSaveChanges)
        } catch { "ERR $f : $_" }
    }
} finally { $e.Stop() }
