# In-process xUnit runner

Use this when VSTest cannot open its local TCP communication socket. It runs
the existing four test assemblies through xUnit's own discovery and execution
APIs, preserving theories, fixtures, asynchronous tests and skips. No test
filter is applied. An empty assembly, infrastructure failure, timeout or failed
test returns a nonzero process exit code. No packages are added.

```sh
dotnet run --project tools/TestRunner.InProcess -c Release
```

In a restricted environment with cached packages, build and run separately:

```sh
dotnet restore tools/TestRunner.InProcess --ignore-failed-sources -p:NuGetAudit=false -m:1 -nodeReuse:false
dotnet build tools/TestRunner.InProcess -c Release --no-restore -m:1 -nodeReuse:false -p:UseSharedCompilation=false
ALSOFT_DRIVERS=null dotnet tools/TestRunner.InProcess/bin/Release/net10.0/TestRunner.InProcess.dll
```

`ALSOFT_DRIVERS=null` selects OpenAL Soft's null output backend when the desktop
audio server is inaccessible. Audio-device tests then exercise that backend,
not the physical sound card. This runner does not enable graphical acceptance
or replace normal `dotnet test` where VSTest is available.
