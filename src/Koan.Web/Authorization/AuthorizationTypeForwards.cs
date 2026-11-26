using System.Runtime.CompilerServices;
using Koan.Web.Authorization;
using Koan.Web.Hooks;

[assembly: TypeForwardedTo(typeof(AgentGrant))]
[assembly: TypeForwardedTo(typeof(IAgentGrantStore))]
[assembly: TypeForwardedTo(typeof(GrantClaims))]
[assembly: TypeForwardedTo(typeof(IAuthorize))]
[assembly: TypeForwardedTo(typeof(AuthorizeRequest))]
[assembly: TypeForwardedTo(typeof(IAuthorizationProvider))]
[assembly: TypeForwardedTo(typeof(AuthorizeDefault))]
[assembly: TypeForwardedTo(typeof(AuthorizeOptions))]
[assembly: TypeForwardedTo(typeof(AuthorizeDecision))]
