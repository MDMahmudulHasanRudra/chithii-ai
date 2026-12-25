using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using RudraAI.Api.Controllers;
using RudraAI.Api.Options;

namespace RudraAI.Api.Tests.Workspace;

public class WorkspaceBodyLimitTests
{
    private sealed class BodySize(bool isReadOnly) : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => isReadOnly;
        public long? MaxRequestBodySize { get; set; } = 30_000_000;
    }

    private static long? LimitAfterFilter(BodySize feature)
    {
        var http = new DefaultHttpContext();
        http.Features.Set<IHttpMaxRequestBodySizeFeature>(feature);
        var context = new ResourceExecutingContext(
            new ActionContext(http, new RouteData(), new ActionDescriptor()), [], new List<IValueProviderFactory>());

        new WorkspaceBodyLimit(Microsoft.Extensions.Options.Options.Create(new WorkspaceOptions { MaxFileBytes = 1_000 }))
            .OnResourceExecuting(context);
        return feature.MaxRequestBodySize;
    }

    [Fact]
    public void The_body_is_limited_before_it_is_read()
        => Assert.Equal(1_000 * 6 + 65_536, LimitAfterFilter(new BodySize(isReadOnly: false)));

    [Fact]
    public void A_body_that_is_already_being_read_is_left_alone()
        => Assert.Equal(30_000_000, LimitAfterFilter(new BodySize(isReadOnly: true)));
}
