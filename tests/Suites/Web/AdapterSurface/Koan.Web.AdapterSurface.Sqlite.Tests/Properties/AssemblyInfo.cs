using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

[assembly: WebApplicationFactoryContentRoot(
    key: "Koan.Web.AdapterSurface.Sqlite.Tests",
    contentRootPath: ".",
    contentRootTest: "Koan.Web.AdapterSurface.Sqlite.Tests.dll",
    priority: "0")]
