using System.Buffers.Binary;
using System.Collections;
using System.Resources;
using CryptoInvestmentManagement.Desktop.Views;
using Xunit;

namespace CryptoInvestmentManagement.Desktop.Tests;

public sealed class BrandingResourceTests
{
    [Fact]
    public void WpfAssemblyContainsTheOfficialIconAndBothDisplaySizes()
    {
        var desktop = typeof(MainWindow).Assembly;
        var pack = Assert.Single(desktop.GetManifestResourceNames(),
            name => name.EndsWith(".g.resources", StringComparison.Ordinal));
        using var source = desktop.GetManifestResourceStream(pack);
        using var resources = new ResourceReader(source!);
        var entries = resources.Cast<DictionaryEntry>().ToDictionary(entry => (string)entry.Key,
            entry => entry.Value, StringComparer.OrdinalIgnoreCase);

        var icon = Bytes(entries["assets/branding/cim.ico"]);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(icon.AsSpan(4));
        Assert.Equal(7, count);
        Assert.Equal(new[] { 16, 24, 32, 48, 64, 128, 256 },
            Enumerable.Range(0, count).Select(index => icon[6 + index * 16] is 0 ? 256 : icon[6 + index * 16]).Order());

        foreach (var size in new[] { 32, 128 })
        {
            var png = Bytes(entries[$"assets/branding/png/cim-{size}.png"]);
            Assert.Equal(size, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
            Assert.Equal(size, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
            Assert.Equal(6, png[25]);
        }

        Assert.DoesNotContain(entries.Keys, key => key.Contains("/previews/", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entries.Keys, key => key.EndsWith(".svg", StringComparison.OrdinalIgnoreCase));
    }

    private static byte[] Bytes(object? entry)
    {
        using var source = Assert.IsAssignableFrom<Stream>(entry);
        using var bytes = new MemoryStream();
        source.CopyTo(bytes);
        return bytes.ToArray();
    }
}
