using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Api.Security;

/// <summary>
/// Declares the bearer token in the OpenAPI document: the Swagger shows its "Authorize" button
/// only for a declared scheme, and sends the token pasted there with every call.
/// </summary>
internal sealed class BearerTokenDocument : IOpenApiDocumentTransformer
{
    public const string Scheme = "Bearer";

    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[Scheme] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            Description = "Tokens:User for the searches, Tokens:Worker for the worker's routes.",
        };
        document.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(Scheme, document)] = [] }];
        return Task.CompletedTask;
    }
}
