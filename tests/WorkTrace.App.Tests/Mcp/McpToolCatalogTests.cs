using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using WorkTrace.App.Mcp;

namespace WorkTrace.App.Tests.Mcp;

/// <summary>What a connecting assistant is shown: the list of tools, their arguments and their safety hints.</summary>
public sealed class McpToolCatalogTests
{
    private static readonly string[] ReadTools = ["get_status", "list_topics", "get_time_report", "get_day_timeline", "list_gaps", "list_manual_entries", "get_topic_activity"];
    private static readonly string[] ActionTools = ["start_timer", "stop_timer", "add_manual_entry", "assign_gap", "pin_topic", "unpin_topic"];

    private static List<McpServerTool> Tools()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkTraceMcp();
        using var provider = services.BuildServiceProvider();
        return [.. provider.GetServices<McpServerTool>()];
    }

    [Fact]
    public void The_server_offers_exactly_the_reading_and_the_action_tools()
    {
        var names = Tools().Select(tool => tool.ProtocolTool.Name).ToList();

        Assert.Equal(ReadTools.Concat(ActionTools).Order(StringComparer.Ordinal), names.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_tool_is_described_and_takes_snake_case_arguments()
    {
        Assert.All(Tools(), tool =>
        {
            var protocol = tool.ProtocolTool;
            Assert.False(string.IsNullOrWhiteSpace(protocol.Description), protocol.Name);
            Assert.False(string.IsNullOrWhiteSpace(protocol.Title), protocol.Name);
            if (protocol.InputSchema.TryGetProperty("properties", out var properties))
            {
                Assert.All(properties.EnumerateObject(), argument =>
                {
                    Assert.Matches("^[a-z]+(_[a-z]+)*$", argument.Name);
                    Assert.True(argument.Value.TryGetProperty("description", out var description) && description.GetString() is { Length: > 10 },
                        $"{protocol.Name}.{argument.Name} has no description");
                });
            }
        });
    }

    [Fact]
    public void Reading_tools_are_marked_read_only_and_no_tool_is_marked_destructive_or_open_world()
    {
        var tools = Tools().ToDictionary(tool => tool.ProtocolTool.Name, tool => tool.ProtocolTool.Annotations!);

        Assert.All(ReadTools, name => Assert.True(tools[name].ReadOnlyHint, name));
        Assert.All(ActionTools, name => Assert.False(tools[name].ReadOnlyHint ?? false, name));
        Assert.All(tools, tool => Assert.False(tool.Value.DestructiveHint ?? true, tool.Key));
        Assert.All(tools, tool => Assert.False(tool.Value.OpenWorldHint ?? true, tool.Key));
    }

    [Fact]
    public void The_topic_argument_is_required_where_a_topic_is_needed()
    {
        var tools = Tools().ToDictionary(tool => tool.ProtocolTool.Name, tool => tool.ProtocolTool.InputSchema);

        static string[] Required(JsonElement schema) =>
            schema.TryGetProperty("required", out var required) ? [.. required.EnumerateArray().Select(item => item.GetString()!)] : [];

        Assert.Equal(["topic_id"], Required(tools["start_timer"]));
        Assert.Equal(["topic_id", "start", "end"], Required(tools["add_manual_entry"]));
        Assert.Equal(["start", "end"], Required(tools["assign_gap"]));
        Assert.Equal(["topic_id"], Required(tools["get_topic_activity"]));
        Assert.Empty(Required(tools["get_time_report"]));
        Assert.Empty(Required(tools["get_status"]));
    }
}
