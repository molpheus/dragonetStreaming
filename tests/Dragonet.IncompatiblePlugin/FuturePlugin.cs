using Dragonet.Sdk;
namespace Dragonet.IncompatiblePlugin;
public sealed class FuturePlugin : PluginBase {
    public override PluginInfo Info=>new("test.future","Incompatible fixture","1.0",2);
    public override IReadOnlyList<Capability> Capabilities=>[];
}
