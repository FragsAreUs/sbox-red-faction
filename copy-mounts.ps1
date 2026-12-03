# The test game runs the mounts from its own code (in the s&box editor a game can), so their files are copied into it. Run it after changing GeoMod.
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$code = Join-Path $root 'TestGame\Code\GeoMod'
if (Test-Path $code) { Remove-Item $code -Recurse -Force }
Copy-Item (Join-Path $root 'GeoMod\Code') -Destination $code -Recurse -Exclude 'obj', 'bin', 'Properties', '*.csproj'
Remove-Item (Join-Path $code 'Assembly.cs')
$shaders = Join-Path $root 'TestGame\Assets\shaders'
New-Item -ItemType Directory -Force $shaders | Out-Null
Copy-Item (Join-Path $root 'GeoMod\Assets\shaders\*') -Destination $shaders -Force
