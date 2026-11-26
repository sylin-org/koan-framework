using Koan.Web.Hosting;
using Microsoft.AspNetCore.Builder;

namespace Koan.Web.Forms.Hosting;

internal sealed class FormMethodPipelineContributor : IKoanWebPipelineContributor
{
    public KoanWebPipelineStage Stage => KoanWebPipelineStage.BeforeRouting;

    public int Order => -100;

    public void Configure(IApplicationBuilder app)
    {
        if (FormMethod.Served(app.ApplicationServices))
        {
            app.Use(new FormMethod().Override);
        }
    }
}
