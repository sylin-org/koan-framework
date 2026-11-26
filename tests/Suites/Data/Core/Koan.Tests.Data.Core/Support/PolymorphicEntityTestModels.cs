using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Tests.Data.Core.Support;

public class PolymorphicEntityTestMedia : Entity
{
    public string Kind { get; set; } = "";
    public PolymorphicEntityTestMedia? Related { get; set; }

    public class Anime : PolymorphicEntityTestMedia
    {
        public int? Episodes { get; set; }

        [Timestamp(OnSave = true)]
        public DateTimeOffset UpdatedAt { get; set; }
    }

    public sealed class SpecialAnime : Anime
    {
        public string? BonusFeature { get; set; }
    }

    public sealed class Manga : PolymorphicEntityTestMedia
    {
        public int? Volumes { get; set; }
    }
}
