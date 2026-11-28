using System.ComponentModel.Composition;
using NINA.Plugin;
using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;

namespace CollimationNewt.Plugin;

/// <summary>Plugin manifest. Name/version/description come from Properties/AssemblyInfo.cs.
/// The options page DataTemplate is keyed "Newton-Kollimation_Options" (Views/Templates.xaml).</summary>
[Export(typeof(IPluginManifest))]
public class CollimationNewtPlugin : PluginBase {
    [ImportingConstructor]
    public CollimationNewtPlugin(IProfileService profileService) {
        Settings = new PluginSettings(profileService);
    }

    public PluginSettings Settings { get; }
}
