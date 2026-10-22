using System.Reflection;
using System.Runtime.Loader;
using Dragonet.Sdk;
namespace Dragonet.Core;
public sealed record PluginEntry(Type Type,PluginInfo Info,IReadOnlyList<Capability> Capabilities) {
    public bool Is<T>()=>typeof(T).IsAssignableFrom(Type);
    public IPlugin Create()=>(IPlugin)Activator.CreateInstance(Type)!;
    public override string ToString()=>Info.Name;
}
public sealed class PluginCatalog(IEnumerable<Assembly>? sharedAssemblies=null,IEnumerable<string>? compatibleFrameworkAssemblies=null) : IAsyncDisposable {
    private readonly HashSet<string> compatibleFrameworks=new(compatibleFrameworkAssemblies??[]);
    private readonly IReadOnlyDictionary<string,Assembly> shared=(sharedAssemblies??[]).Append(typeof(IPlugin).Assembly).Distinct().ToDictionary(a=>a.GetName().Name!);
    private readonly List<PluginContext> contexts=[];
    public List<PluginEntry> Entries {get;}=[];
    public List<string> Errors {get;}=[];
    public async Task LoadAsync(string directory) {
        if(!Directory.Exists(directory))return;
        foreach(var dll in Directory.EnumerateFiles(directory,"Dragonet.*.dll",SearchOption.AllDirectories)) {
            if(Path.GetFileName(dll)=="Dragonet.Sdk.dll")continue;
            PluginContext? context=null;
            try {
                context=new(Path.GetFullPath(dll),shared,compatibleFrameworks);var assembly=context.LoadFromAssemblyPath(Path.GetFullPath(dll));
                var discovered=new List<PluginEntry>();
                foreach(var type in assembly.GetTypes().Where(t=>!t.IsAbstract && typeof(IPlugin).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes)!=null)) {
                    await using var plugin=(IPlugin)Activator.CreateInstance(type)!;
                    if(plugin.Info.ApiVersion!=1)throw new InvalidOperationException($"API mismatch: {plugin.Info.Id}");
                    if(Entries.Concat(discovered).Any(e=>e.Info.Id==plugin.Info.Id))throw new InvalidOperationException($"Duplicate plugin ID: {plugin.Info.Id}");
                    discovered.Add(new(type,plugin.Info,plugin.Capabilities));
                }
                if(discovered.Count==0)context.Unload();else {Entries.AddRange(discovered);contexts.Add(context);}
            } catch(Exception ex) {var detail=ex is ReflectionTypeLoadException types?string.Join("\n",types.LoaderExceptions.Where(e=>e!=null).Select(e=>e!.ToString())):ex.ToString();Errors.Add($"{dll}: {detail}");context?.Unload();}
        }
    }
    public ValueTask DisposeAsync() {Entries.Clear();foreach(var c in contexts)c.Unload();contexts.Clear();return ValueTask.CompletedTask;}
    private sealed class PluginContext(string path,IReadOnlyDictionary<string,Assembly> shared,HashSet<string> compatibleFrameworks) : AssemblyLoadContext(isCollectible:true) {
        private readonly AssemblyDependencyResolver resolver=new(path);
        protected override Assembly? Load(AssemblyName name) {
            if(name.Name!=null && shared.TryGetValue(name.Name,out var assembly)) {
                var actual=assembly.GetName().Version;
                // Opt-in framework projection forwarding only. SDK/Core contracts stay exact-version.
                bool forward=compatibleFrameworks.Contains(name.Name) && name.Name is not("Dragonet.Sdk" or "Dragonet.Core") && actual!=null && name.Version!=null && actual.Major==name.Version.Major && actual.Minor==name.Version.Minor && actual>=name.Version;
                if(name.Version!=actual && !forward)throw new FileLoadException("Shared assembly version mismatch: "+name.Name);
                return assembly;
            }
            var p=resolver.ResolveAssemblyToPath(name);return p==null?null:LoadFromAssemblyPath(p);
        }
        protected override nint LoadUnmanagedDll(string name) {
            var p=resolver.ResolveUnmanagedDllToPath(name);
            if(p==null) {
                var candidate=Path.Combine(Path.GetDirectoryName(path)!,"native",name);
                if(File.Exists(candidate))p=candidate;
            }
            return p==null?0:LoadUnmanagedDllFromPath(p);
        }
    }
}
