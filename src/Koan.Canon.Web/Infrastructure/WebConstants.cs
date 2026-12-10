namespace Koan.Canon.Web.Infrastructure;

public static class WebConstants
{
    public static class Routes
    {
        public const string CanonPrefix = "/api/canon";
        public const string Models = CanonPrefix + "/models";
    }

    public static class Tags
    {
        /// <summary>
        /// The prefix every tag an HTTP request supplies is recorded under (SEC-0044): a supplied tag is what the caller
        /// said, never lineage the runtime established, so it cannot collide with a framework tag.
        /// </summary>
        public const string SuppliedPrefix = "supplied:";
    }
}
