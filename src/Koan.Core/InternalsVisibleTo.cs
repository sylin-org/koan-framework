using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Koan.Core.Tests")]
[assembly: InternalsVisibleTo("Koan.Tests.Integration.Bootstrap")]
[assembly: InternalsVisibleTo("Koan.Tests.AI.Unit")] // AdapterHttp transport seam: the AI retry classification specs
[assembly: InternalsVisibleTo("Koan.Tests.Data.Core")] // KoanLog.TestSink seam — X-f2-failure-coverage ConfigWarning capture
[assembly: InternalsVisibleTo("Koan.Tests.Data.Core.Unit")]
[assembly: InternalsVisibleTo("Koan.Testing.Hosting")] // host.Exposure(): koan.exposure.json is written and compared by the one serializer
