# Run after packaging. Use an isolated package directory to avoid stale local versions.
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $work = Join-Path (Resolve-Path artifacts) ([guid]::NewGuid().ToString())
    New-Item -ItemType Directory -Path $work | Out-Null
    [xml]$project = Get-Content src/SignalR.ProtocolBridge/SignalR.ProtocolBridge.csproj -Raw -Encoding UTF8
    $version = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText.Trim()
    $file = Resolve-Path "artifacts/SignalR.ProtocolBridge.$version.nupkg"
    $zip = [IO.Compression.ZipFile]::OpenRead($file)
    try {
        $zip.Entries.FullName
        $reader = New-Object IO.StreamReader($zip.GetEntry('SignalR.ProtocolBridge.nuspec').Open())
        try { [xml]$spec = $reader.ReadToEnd() } finally { $reader.Dispose() }
        if ($spec.GetElementsByTagName('dependency').Count) { throw 'Unexpected NuGet dependency' }
        $dll = Join-Path $work 'SignalR.ProtocolBridge.dll'
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('lib/net48/SignalR.ProtocolBridge.dll'), $dll)
    } finally { $zip.Dispose() }
    $refs = [Reflection.Assembly]::ReflectionOnlyLoadFrom($dll).GetReferencedAssemblies()
    foreach ($ref in $refs) {
        $ref.FullName
        if ($ref.Name -notin 'mscorlib','System','System.Core','System.Net.Http','System.Web.Extensions') {
            throw "Unexpected reference $ref"
        }
    }

    $cache = (dotnet nuget locals global-packages --list) -replace '^.*?:\s+', ''
    foreach ($classic in $false,$true) {
        $dir = Join-Path $work "classic-$classic"
        New-Item -ItemType Directory -Path $dir | Out-Null
        $extra = ''
        $setup = ''
        if ($classic) {
            $extra = '<PackageReference Include="Microsoft.AspNet.SignalR.Client" Version="2.4.3" />'
            $setup = 'using (var old = new Microsoft.AspNet.SignalR.Client.HubConnection("http://localhost/")) { System.Console.WriteLine(old.State); }'
        }
        foreach ($bridge in $false,$true) {
            $reference = ''
            $body = ''
            if ($bridge) {
                $reference = '<PackageReference Include="SignalR.ProtocolBridge" Version="{0}" />' -f $version
                $body = 'using (var c = new SignalR.ProtocolBridge.HubConnection("http://localhost/hub")) { System.Console.WriteLine(c.State); }'
            }
            "<Project Sdk='Microsoft.NET.Sdk'><PropertyGroup><TargetFramework>net48</TargetFramework><OutputType>Exe</OutputType></PropertyGroup><ItemGroup>$extra$reference</ItemGroup></Project>" |
                Set-Content "$dir/Consumer.csproj"
            "class Program { static void Main() { $setup $body } }" | Set-Content "$dir/Program.cs"
            dotnet restore $dir -m:1 --packages "$work/packages" --source artifacts --source $cache -p:NuGetAudit=false
            if ($LASTEXITCODE) { throw 'Restore failed' }
            dotnet build $dir -m:1 --no-restore -p:UseSharedCompilation=false -v:q
            if ($LASTEXITCODE) { throw 'Consumer failed' }
            $bin = "$dir/bin/Debug/net48"
            & "$bin/Consumer.exe"
            if ($LASTEXITCODE) { throw 'Runtime failure' }
            $libraries = (Get-Content "$dir/obj/project.assets.json" -Raw | ConvertFrom-Json).libraries.PSObject.Properties.Name
            $libraries
            $snapshot = @(
                Get-ChildItem "$bin/*.dll" -Exclude SignalR.ProtocolBridge.dll | Get-FileHash | Select-Object -ExpandProperty Hash
                Get-Content "$bin/Consumer.exe.config"
                $libraries | Where-Object { $_ -and $_ -notlike 'SignalR.ProtocolBridge/*' }
            ) -join '|'
            if (!$bridge) { $before = $snapshot }
            elseif ($before -ne $snapshot) { throw 'Dependency or configuration change' }
            elseif ((Get-FileHash "$bin/SignalR.ProtocolBridge.dll").Hash -ne (Get-FileHash $dll).Hash) { throw 'DLL mismatch' }
        }
    }
    Write-Output 'Package audit passed.'
} finally { Pop-Location }
