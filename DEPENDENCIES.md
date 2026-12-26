# Dependency audit for 0.2.0

The Windows PowerShell audit examined the release NuGet package, extracted
its library, inspected assembly references and compared before and after
builds of two net48 console consumers. Run `audit.ps1` after packing.

| Assembly referenced by SignalR.ProtocolBridge.dll | Version |
| --- | --- |
| mscorlib | 4.0.0.0 |
| System | 4.0.0.0 |
| System.Core | 4.0.0.0 |
| System.Net.Http | 4.2.0.0 |
| System.Web.Extensions | 4.0.0.0 |

All five ship with the framework. The net48 nuspec dependency group is empty.
Framework assembly declarations cover System.Net.Http and System.Web.Extensions.
The only packaged runtime file is `lib/net48/SignalR.ProtocolBridge.dll`.
There are zero direct or transitive runtime NuGet dependencies. No prohibited
libraries appeared in the assembly references, package or clean restore graph.

| Consumer | Result |
| --- | --- |
| Empty net48 application | Only SignalR.ProtocolBridge 0.2.0 added. Instantiated and disposed a connection. |
| Classic client 2.4.3 application | Both connection types instantiated in one process. Classic client and Newtonsoft.Json 6.0.4 remained unchanged. |

For both fixtures the installed DLL matched the package by SHA-256. The audit
compared other DLL hashes, restored dependency lists and generated configuration.
No upgrades or binding redirect changes were observed. Classic packages came
from the local package cache for test purposes only. This check covers loading
and construction. It does not exercise a live classic server.

The consuming application was unavailable. Its particular Newtonsoft.Json
version, configuration and DTO contracts remain unverified. The bridge uses
framework JavaScriptSerializer and has no Newtonsoft.Json assembly reference.
The test servers use ASP.NET Core shared runtimes outside the distribution.

## Build identifiers

- DLL SHA-256 `8E2E30AB6B66E9B119B4E8810DCFC1EC28C7DF8A5ABE3225E21EA207FB56326E`
- Package SHA-256 `9A6B216B084E2C94E8DD70BC123F3AE2064374472094A9AEDBB981395F7E7235`
