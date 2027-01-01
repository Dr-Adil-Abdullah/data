# Convenience shortcuts in this checkout only. Never replace an existing file; if the folder
# moves, delete the old shortcuts and run START-AREA11.bat again to regenerate them.
# The guide shortcut targets the standalone HTML file directly. Its name is intended
# to keep it between RUN TESTS and START AREA11 in Explorer's name sort.
$root = Split-Path -Parent $PSScriptRoot
$icon = Join-Path $root 'dotnet\Area11.Desktop\Resources\area11.ico'
if (-not (Test-Path -LiteralPath $icon -PathType Leaf)) { exit 1 }
try {
    $shell = New-Object -ComObject WScript.Shell -ErrorAction Stop
    foreach ($item in @(
        @{ Name = '! START AREA11.lnk'; Target = 'START-AREA11.bat'; Description = 'Start Area11' },
        @{ Name = '! RUN TESTS.lnk'; Target = 'RUN-TESTS.bat'; Description = 'Run the Area11 tests' },
        @{ Name = '! RUN TESTS GUIDE.lnk'; Target = 'docs\AREA11-COMPLETE-TESTING-GUIDE.html'; Description = 'Open the Urdu Area11 testing guide' }
    )) {
        $path = Join-Path $root $item.Name
        $target = Join-Path $root $item.Target
        if ((Test-Path -LiteralPath $path) -or -not (Test-Path -LiteralPath $target -PathType Leaf)) { continue }
        $shortcut = $shell.CreateShortcut($path)
        $shortcut.TargetPath = $target
        $shortcut.WorkingDirectory = $root
        $shortcut.IconLocation = "$icon,0"
        $shortcut.Description = $item.Description
        $shortcut.Save()
    }
} catch {
    Write-Error 'Could not create the optional Area11 shortcuts. The .bat files still work.'
    exit 1
}
