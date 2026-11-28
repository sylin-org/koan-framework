using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace KoanAgentApp;

[Route("api/tickets")]
public class TicketsController : EntityController<Ticket>;
