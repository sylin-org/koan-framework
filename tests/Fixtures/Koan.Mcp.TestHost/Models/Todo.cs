using Koan.Mcp;
using Koan.Data.Core.Model;

namespace Koan.Mcp.TestHost.Models;

[McpEntity(Name = "Todo", Description = "Test todo entity", Exposure = McpExposureMode.Full)]
public sealed class Todo : Entity
{
    public string Title { get; set; } = "";
    public bool Completed { get; set; }
}