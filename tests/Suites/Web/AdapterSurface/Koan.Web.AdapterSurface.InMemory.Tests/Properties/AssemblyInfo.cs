using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

[assembly: WebApplicationFactoryContentRoot(
    key: "Koan.Web.AdapterSurface.InMemory.Tests",
    contentRootPath: ".",
    contentRootTest: "Koan.Web.AdapterSurface.InMemory.Tests.dll",
    priority: "0")]
