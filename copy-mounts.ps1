# The games run the mounts and the engine from their own code (in the s&box editor a game can), so their files are copied into each. Run it after changing GeoMod or Engine.
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
foreach ($game in 'TestGame', 'RfaTest') {
	if (-not (Test-Path (Join-Path $root "$game\Code"))) { continue }
	$code = Join-Path $root "$game\Code\GeoMod"
	if (Test-Path $code) { Remove-Item $code -Recurse -Force }
	Copy-Item (Join-Path $root 'GeoMod\Code') -Destination $code -Recurse -Exclude 'obj', 'bin', 'Properties', '*.csproj'
	Remove-Item (Join-Path $code 'Assembly.cs')
	$engine = Join-Path $root "$game\Code\Engine"
	if (Test-Path $engine) { Remove-Item $engine -Recurse -Force }
	Copy-Item (Join-Path $root 'Engine\Code') -Destination $engine -Recurse -Exclude 'obj', 'bin', 'Properties', '*.csproj'
	$shaders = Join-Path $root "$game\Assets\shaders"
	New-Item -ItemType Directory -Force $shaders | Out-Null
	Copy-Item (Join-Path $root 'GeoMod\Assets\shaders\*') -Destination $shaders -Force
}
# SandboxTest runs the mount alone under s&box's Sandbox, as sbox-mounts' projects do: its code is the mount's, Assembly.cs and all
$code = Join-Path $root 'SandboxTest\Code\GeoMod'
if (Test-Path $code) { Remove-Item $code -Recurse -Force }
New-Item -ItemType Directory -Force (Join-Path $root 'SandboxTest\Code') | Out-Null
Copy-Item (Join-Path $root 'GeoMod\Code') -Destination $code -Recurse -Exclude 'obj', 'bin', 'Properties', '*.csproj'
$shaders = Join-Path $root 'SandboxTest\Assets\shaders'
New-Item -ItemType Directory -Force $shaders | Out-Null
Copy-Item (Join-Path $root 'GeoMod\Assets\shaders\*') -Destination $shaders -Force
