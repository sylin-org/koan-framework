using Koan.Benchmarks.Harness;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace Koan.Benchmarks.Model;

[Route(BenchmarkConstants.Http.KoanRoute)]
public class BenchCustomersController : EntityController<BenchCustomer>;
