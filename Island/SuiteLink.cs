using System.IO;
using System.Text;
using System.Windows;
using AI_Island.Views;

namespace AI_Island;

internal static class SuiteLink {
    internal static readonly bool Managed=Environment.GetCommandLineArgs().Contains("--suite");
    internal static bool Agents=!Managed || Environment.GetCommandLineArgs().Contains("--agents");
    internal static volatile bool Messages,Cloud,Balances,Weather;
    internal static void Options(string options){
        var flags=options.Split(',');
        Messages=flags.Contains("messages");
        Cloud=Messages && flags.Contains("cloud");
        Balances=flags.Contains("balances");
        bool weather=flags.Contains("weather");
        if(Weather!=weather){
            Weather=weather;
            if(weather)Services.WeatherService.Start();else Services.WeatherService.Stop();
        }
        if(Messages)Services.ImMonitorService.Start();
        if(Balances){Services.BalanceLedgerService.Start();Services.QwenBalanceService.Start();}
        PopupPageWindow.SyncOptions();
    }
    internal static System.Windows.Media.FontFamily CapsuleFace(int index){
        const string fallback="Microsoft YaHei UI, Segoe UI";
        if(index==0){
            try{
                var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AI-Island","Fonts");
                if(File.Exists(Path.Combine(folder,"MiSans-Regular.ttf")))
                    return new System.Windows.Media.FontFamily(new Uri(folder+Path.DirectorySeparatorChar),"./MiSans-Regular.ttf#MiSans, "+fallback);
            }catch(ArgumentException){}
        }
        return new System.Windows.Media.FontFamily(index switch {
            1=>fallback,2=>"Segoe UI, Microsoft YaHei UI",3=>"DengXian, "+fallback,
            4=>"Consolas, "+fallback,_=>"MiSans, "+fallback
        });
    }
    static StreamWriter? pipe;
    internal static void Attach(IslandWindow island){
        if(!Managed)return;
        pipe=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true};
        pipe.WriteLine("ready");
        _=Task.Run(async ()=>{
            try{
                using var input=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8);
                while(await input.ReadLineAsync() is string command){
                    await island.Dispatcher.InvokeAsync(()=>{
                        if(command.StartsWith("font:") && int.TryParse(command[5..],out var face)){
                            island.Resources["CapsuleFace"]=CapsuleFace(face);return;
                        }
                        if(command.StartsWith("options:")){Options(command[8..]);return;}
                        switch(command){
                        case "perf": PerfPanelWindow.Open();break;
                        case "usage": TokenWindow.Open();break;
                        case "course": CourseWindow.Open();break;
                        case "popup": PopupPageWindow.OpenBelow(island);break;
                        case "feed:on": case "feed:off":
                            Agents=command=="feed:on";island.SetAgentFeed(Agents);break;
                        }
                    });
                }
            }catch(Exception ex){App.Log("suite "+ex.GetType().Name);}
            finally{
                if(!island.Dispatcher.HasShutdownStarted)await island.Dispatcher.InvokeAsync(()=>{
                    IslandWindow.AllowClose();Application.Current.Shutdown();
                });
            }
        });
    }
    internal static void Publish(bool codex,bool done,Services.AgentSample[] others){
        if(pipe==null || !Agents)return;
        var flags=others.Select(s=>s.App).Where(s=>s is "WorkBuddy" or "Claude Code" or "Antigravity").Distinct().ToList();
        if(codex)flags.Add("Codex");
        if(done)flags.Add("done");
        try{pipe.WriteLine("activity:"+string.Join(",",flags));}catch(IOException){}
    }
}
