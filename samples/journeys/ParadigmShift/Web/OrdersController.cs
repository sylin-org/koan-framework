using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using ParadigmShift.Domain;

namespace ParadigmShift.Web;

[Route("api/orders")]
public class OrdersController : EntityController<Order>;
