using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.WebpArtwork;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>WebP quality from 1 to 100, where 100 means lossless.</summary>
    public int Quality { get; set; } = 90;
}

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "WebP Artwork";

    public override Guid Id => Guid.Parse("0d5c7a52-6a55-4f0e-9d3c-2f8f5f1c7b41");

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo { Name = Name, EmbeddedResourcePath = $"{GetType().Namespace}.configPage.html" }
    ];
}
