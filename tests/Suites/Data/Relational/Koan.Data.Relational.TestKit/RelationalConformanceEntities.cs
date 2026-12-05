using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Data.Relational.TestKit;

public sealed class RelationalSchemaProbeV1 : Entity
{
    public string Val { get; set; } = "";
}

public sealed class RelationalSchemaProbeV2 : Entity
{
    public long Val { get; set; }
}

public sealed class RelationalSchemaProbeV3 : Entity
{
    public string Val { get; set; } = "";
}

public sealed class RelationalSchemaProbeV4 : IEntity<long>
{
    public long Id { get; set; }
    public string Val { get; set; } = "";
}

public sealed class RelationalIndexDriftV1 : Entity
{
    [Index]
    public int Code { get; set; }

    public int Rank { get; set; }
}

public sealed class RelationalIndexDriftV2 : Entity
{
    [Index(Unique = true)]
    public int Code { get; set; }

    public int Rank { get; set; }
}

public sealed class RelationalIndexDriftV2Required : Entity
{
    [Index(Unique = true, Required = true)]
    public int Code { get; set; }

    public int Rank { get; set; }
}

public sealed class RelationalFailureProbe : Entity
{
    [Index(Unique = true)]
    public int Code { get; set; }

    public string Title { get; set; } = "";
}

public sealed class RelationalLexicalProbe : Entity
{
    [Searchable]
    public string Title { get; set; } = "";

    [Searchable]
    public string Body { get; set; } = "";

    public string Author { get; set; } = "";
}
