using Microsoft.UI.Xaml;
namespace Dragonet.App;
public partial class App : Application {
    private Window? window;
    public App(){
        Environment.CurrentDirectory=AppContext.BaseDirectory;
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>LogStartupError(e.ExceptionObject.ToString()??"Unknown exception");
        UnhandledException+=(_,e)=>LogStartupError(e.Message+Environment.NewLine+Describe(e.Exception));
        try{InitializeComponent();}catch(Exception e){LogStartupError(Describe(e));throw;}
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args){
        try{window=new MainWindow();window.Activate();}catch(Exception e){LogStartupError(Describe(e));throw;}
    }
    private static string Describe(Exception exception){
        var text=new System.Text.StringBuilder(exception.ToString());
        foreach(System.Collections.DictionaryEntry entry in exception.Data)text.AppendLine().Append(entry.Key).Append(": ").Append(entry.Value);
        return text.ToString();
    }
    private static void LogStartupError(string text){
        try{
            var root=Environment.GetEnvironmentVariable("DRAGONET_DIAGNOSTICS_DIRECTORY")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Dragonet");
            Directory.CreateDirectory(root);File.AppendAllText(Path.Combine(root,"startup-error.log"),DateTimeOffset.Now.ToString("O")+Environment.NewLine+text+Environment.NewLine);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
}
