using System.IO;
using System.Text.Json;
using AgentDebugToolkit.Core;
using Xunit;

namespace AgentDebugToolkit.UiAutomation.Tests;

/// <summary>A deeply nested tree must be written as JSON instead of failing at the serializer's default depth.</summary>
public sealed class DeepOutputTests
{
    private sealed class Node
    {
        public string? Name { get; set; }
        public List<Node> Children { get; set; } = new();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteSuccess_WritesATreeFarDeeperThanTheDefaultJsonLimit(bool preserveNullFields)
    {
        const int levels = 200;
        var root = new Node { Name = "leaf" };
        for (var i = 1; i < levels; i++)
        {
            root = new Node { Children = { root } };
        }

        var original = Console.Out;
        using var captured = new StringWriter();
        try
        {
            Console.SetOut(captured);
            JsonOutput.WriteSuccess(new { root }, preserveNullFields);
        }
        finally
        {
            Console.SetOut(original);
        }

        using var document = JsonDocument.Parse(captured.ToString(), new JsonDocumentOptions { MaxDepth = 1000 });
        var node = document.RootElement.GetProperty("root");
        var count = 1;
        while (node.GetProperty("Children").GetArrayLength() > 0)
        {
            node = node.GetProperty("Children")[0];
            count++;
        }

        Assert.Equal(levels, count);
        Assert.Equal("leaf", node.GetProperty("Name").GetString());
    }
}
