using ModelContextProtocol.Protocol;

namespace WorkTrace.App.Mcp;

public static class McpServiceCollectionExtensions
{
    /// <summary>What a connecting assistant is told about this server.</summary>
    public const string Instructions =
        "WorkTrace is a local Windows time tracker that bills parallel threads of work per topic (client / project / task). "
        + "Dates and times are local to the user's machine; durations are decimal hours unless a field says minutes. "
        + "Topic ids come from list_topics. "
        + "Private, ignored and not-yet-triaged activity is never available through this server, and neither are the user's rules. "
        + "The user decides in the WorkTrace dashboard (Ustawienia → Asystent AI (MCP)) whether detail tools and action tools work: "
        + "when a tool answers that it is switched off, tell the user where to switch it on instead of retrying. "
        + "The interface and the data are in Polish.";

    /// <summary>
    /// The MCP server with its tools, the access door and the call log. The endpoint itself is mapped with
    /// <c>MapMcp(McpAccess.Path)</c> and guarded by <see cref="WorkTrace.App.Hosting.DashboardSecurityMiddleware"/>.
    /// Requires the app services (<c>AddWorkTraceAppServices</c>), <c>DatabaseMaintenance</c> and <c>DashboardEndpoint</c>.
    /// </summary>
    public static IServiceCollection AddWorkTraceMcp(this IServiceCollection services)
    {
        services.AddSingleton<McpAccess>();
        services.AddSingleton<McpAuditLog>();
        services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = "worktrace",
                    Title = "WorkTrace",
                    Version = typeof(McpAccess).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
                };
                options.ServerInstructions = Instructions;
            })
            // Stateless: every request stands alone, nothing is kept between them and the server never calls back.
            .WithHttpTransport(transport => transport.Stateless = true)
            .WithTools<WorkTraceTools>();
        return services;
    }
}
