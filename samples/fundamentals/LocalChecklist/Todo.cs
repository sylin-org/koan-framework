using System.ComponentModel.DataAnnotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;

namespace LocalChecklist;

public sealed class Todo : Entity
{
    [Required, MaxLength(140)]
    public string Title { get; set; } = string.Empty;
    public bool Done { get; set; }

    public async Task Complete(CancellationToken ct = default)
    {
        Done = true;
        await this.Save(ct);
    }
}
