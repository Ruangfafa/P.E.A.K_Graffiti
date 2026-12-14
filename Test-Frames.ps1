# Run in Windows PowerShell after dotnet build -c Release.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$dll = Join-Path $PSScriptRoot 'artifacts\bin\P.E.A.K_Graffiti\release\ruangfafa.peakgraffiti.dll'
$type = [Reflection.Assembly]::LoadFrom($dll).GetType('PeakGraffiti.Frames', $true)
$read = $type.GetMethod('Read', [Reflection.BindingFlags]'NonPublic,Static')
$fixtures = @{
    'still.png' = 'iVBORw0KGgoAAAANSUhEUgAAAAgAAAAECAYAAACzzX7wAAAAEElEQVR4nGNggIL/YDQgAADykQH/z+izugAAAABJRU5ErkJggg=='
    'motion.gif' = 'R0lGODlhCAAEAIEAAAAAAP8AAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQBCgAAACwAAAAACAAEAAAIDgABAAggsKDBgwgTCgwIACH5BAEPAAAALAUAAwABAAEAgQAAAP8AAAAA/wAAAAgEAAUEBAAh+QQBFAAAACwFAAMAAQABAIEAAAD/AAAAAAAAAAAIBAABBAQAOw=='
    'motion.png' = 'iVBORw0KGgoAAAANSUhEUgAAAAgAAAAECAYAAACzzX7wAAAACGFjVEwAAAADAAAAAM7tusAAAAAaZmNUTAAAAAAAAAAIAAAABAAAAAAAAAAAAAEACgAAt7sThgAAABBJREFUeJxjYICC/2A0IAAA8pEB/8/os7oAAAAaZmNUTAAAAAEAAAABAAAAAQAAAAUAAAADAAMAFAAA7cuxwQAAABFmZEFUAAAAAnicY2Bg+N8AAAKDAYBQt1Z6AAAAGmZjVEwAAAADAAAAAQAAAAEAAAAFAAAAAwABAAUAAGd5+A8AAAARZmRBVAAAAAR4nGNgYGBgAAAABQABTjigjwAAAABJRU5ErkJggg=='
}
foreach ($name in $fixtures.Keys) {
    $file = Join-Path $PSScriptRoot ("artifacts\obj\" + [Guid]::NewGuid() + $name)
    try {
        [IO.File]::WriteAllBytes($file, [Convert]::FromBase64String($fixtures[$name]))
        $result = $read.Invoke($null, @([string]$file))
        $pixels = $type.GetField('Pixels', 'NonPublic,Instance').GetValue($result)
        $ends = $type.GetField('Ends', 'NonPublic,Instance').GetValue($result)
        if (($pixels[0][104..107] -join ',') -ne '0,0,255,255' -or $pixels[0][3] -ne 0) {
            throw "Unexpected BGRA layout or orientation in $name"
        }
        if ($name -eq 'still.png') {
            if ($pixels.Count -ne 1) { throw 'Static PNG frame count' }
        } elseif ($pixels.Count -ne 3 -or ($ends -join ',') -ne '0.1,0.25,0.45') {
            throw "Unexpected frame timing in $name"
        }
        if ($name -eq 'motion.png' -and ($pixels[1][23] -ne 128 -or $pixels[2][23] -ne 0)) {
            throw 'APNG subframe transparency'
        }
        Write-Output "PASS $name"
    } finally {
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
    }
}
