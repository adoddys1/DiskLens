using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Globalization;
using System.Diagnostics;
using System.ComponentModel;

namespace DiskLens;

public static class Program {
    [STAThread]
    public static void Main(){
        // A static dashboard and lists do not need a hardware rendering context.
        RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("ru-RU");
        using var mutex=new Mutex(true,@"Local\DiskLens.Main.1",out bool owner);
        using var signal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\DiskLens.Show.1");
        if(!owner){signal.Set();return;}
        var a=new Application();
        var w=new MainWindow();
        var waiting=ThreadPool.RegisterWaitForSingleObject(signal,(state,t)=>a.Dispatcher.InvokeAsync(w.Wake),null,-1,false);
        a.Run(w);
        waiting.Unregister(null);
    }
}
public partial class MainWindow:Window{
    Snapshot? data;
    string volume=Path.GetPathRoot(Environment.SystemDirectory)!;
    long total,free;
    CancellationTokenSource? scan;
    readonly Options options=Options.Load();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMinutes(1)};
    readonly DispatcherTimer search=new(){Interval=TimeSpan.FromMilliseconds(270)};
    static readonly string[] ColorsList=["#388EDE","#9B8AE0","#C58444","#39B49B","#CE7193","#669EBD","#86B749","#6082AB"];
    static SolidColorBrush Hue(string hex)=>new((Color)ColorConverter.ConvertFromString(hex));
    static string Reports=>Path.Combine(Options.Storage,"Reports");
    string reportFile=>Path.Combine(Reports,"DiskLens-"+volume[0]+".html");
    public MainWindow(){
        InitializeComponent();
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-20);
        Width=Math.Min(Width,SystemParameters.WorkArea.Width-18);
        if(Height<680)WindowState=WindowState.Maximized;
        foreach(var drive in DriveInfo.GetDrives()){
            try{if(drive.DriveType==DriveType.Fixed&&drive.IsReady)Drives.Items.Add(drive.Name);}catch(IOException){}
        }
        Drives.SelectedItem=volume;
        SetupActions();
        search.Tick+=(_,_)=>{search.Stop();Filter();};
        timer.Tick+=async (_,_)=>await Scheduled();
        Page(OverviewNav);
        SaveReport.IsEnabled=false;
        Loaded+=async (_,_)=>{timer.Start();await Run();await Scheduled();};
        Activated+=(_,_)=>Startup.IsChecked=IsStartup();
    }
    void Navigate(object sender,RoutedEventArgs e)=>Page((Button)sender);
    void Page(Button target){
        var pages=new[]{OverviewNav,TreeNav,BigNav,CleanNav,ConfigNav};
        foreach(var b in pages)b.Tag=b==target?"on":null;
        PageTitle.Text=new[]{"Обзор диска","Все папки","Крупные файлы","Очистка","Настройки"}[Array.IndexOf(pages,target)];
        Overview.Visibility=target==OverviewNav?Visibility.Visible:Visibility.Collapsed;
        Config.Visibility=target==ConfigNav?Visibility.Visible:Visibility.Collapsed;
        Clean.Visibility=target==CleanNav?Visibility.Visible:Visibility.Collapsed;
        Explorer.Visibility=target==TreeNav||target==BigNav?Visibility.Visible:Visibility.Collapsed;
        if(Explorer.Visibility==Visibility.Visible){
            big=target==BigNav;
            TreeCard.Visibility=Divider.Visibility=UpButton.Visibility=big?Visibility.Collapsed:Visibility.Visible;
            TreeCol.Width=new GridLength(big?0:233);
            Hint.Text=big?"Поиск по имени файла или пути · от 4 МиБ":"Поиск по названию папки на диске";
            Query.Clear();search.Stop();Filter();
        }
    }
    void OpenRoot(object sender,RoutedEventArgs e){Page(TreeNav);if(data!=null)Jump(data.Root);}
    void OpenCleanup(object sender,RoutedEventArgs e)=>Page(CleanNav);
    public async void Wake(){
        Show();WindowState=WindowState.Normal;Activate();
        if(scan==null&&!cleaning)await Run();
    }
    void Space(){
        var v=new DriveInfo(volume);
        total=v.TotalSize;free=v.AvailableFreeSpace;
        FreeText.Text=Fmt.Size(free);TotalText.Text="из "+Fmt.Size(total);
        FreePercent.Text=$"{100d*free/Math.Max(1,total):N1} % свободно";
        UsedText.Text=$"Занято {Fmt.Size(total-free)}";
        Meter.Children.Clear();Meter.ColumnDefinitions.Clear();
        void Segment(long bytes,string color){
            if(bytes<=0)return;
            var mark=new Border{Background=Hue(color),CornerRadius=new CornerRadius(2),Margin=new Thickness(0,0,1,0)};
            Grid.SetColumn(mark,Meter.ColumnDefinitions.Count);
            Meter.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength((double)bytes/Math.Max(total,1),GridUnitType.Star)});
            Meter.Children.Add(mark);
        }
        long remain=total-free;
        if(data!=null){
            int i=0;
            foreach(var sub in data.Root.Children.Take(8)){
                Segment(sub.Bytes,ColorsList[i++]);remain-=sub.Bytes;
            }
        }
        Segment(remain,"#7491AD");Segment(free,"#85E7C3");
    }
    static void Label(Panel container,string message)=>container.Children.Add(new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,8),Foreground=Hue("#516A79")});
    void Entry(Panel box,string name,long bytes,string hint,string color,Action action){
        var line=new DockPanel();
        var size=new TextBlock{Text=Fmt.Size(bytes),FontWeight=FontWeights.SemiBold,Margin=new Thickness(10,0,0,0)};
        DockPanel.SetDock(size,Dock.Right);line.Children.Add(size);
        var dot=new Border{Width=9,Height=9,CornerRadius=new CornerRadius(3),Background=Hue(color),Margin=new Thickness(0,0,9,0)};
        line.Children.Add(dot);
        line.Children.Add(new TextBlock{Text=name,TextTrimming=TextTrimming.CharacterEllipsis,Foreground=Hue("#096959")});
        var blocks=new StackPanel();blocks.Children.Add(line);
        if(hint.Length>0)blocks.Children.Add(new TextBlock{Text=hint,FontWeight=FontWeights.Normal,Foreground=Hue("#546D7B"),FontSize=12,Margin=new Thickness(18,3,0,1),TextWrapping=TextWrapping.Wrap});
        var btn=new Button{Content=blocks,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(3,8,4,8),BorderThickness=new Thickness(0,0,0,1),BorderBrush=Hue("#E5EDF2"),ToolTip=name};
        btn.Click+=(_,_)=>action();box.Children.Add(btn);
    }
    void Summary(){
        Totals.Children.Clear();Suggestions.Children.Clear();
        if(data==null){
            Label(Totals,"Подсчитываю объём файлов и папок, включая скрытые.");
            Label(Suggestions,"Сравню размеры, отмечу кэши, крупные загрузки и защищённые данные.");
            RunText.Text="Идёт сканирование";ScanInfo.Text="Проверка выполняется в фоне. Файлы не изменяются.";
            return;
        }
        var s=data;
        int i=0;
        foreach(var d in s.Root.Children.Where(d=>d.Bytes>0).Take(8)){
            Entry(Totals,d.Name,d.Bytes,"",ColorsList[i++],()=>Browse(d));
        }
        Entry(Totals,"Файлы в корне",s.Root.Own,"","#7491AD",()=>Browse(s.Root));
        RunText.Text=$"{s.Root.Count:N0} файлов   ·   {s.At:HH:mm}";
        var top=Advice.For(s).ToList();
        var recommendations=top.Where(t=>Path.GetDirectoryName(t.Path)==Path.Combine(Guard.Profile,"Downloads") && File.Exists(t.Path)).Take(3)
            .Concat(top.Where(t=>t.Title=="Корзина")).Concat(top).Distinct().Take(8);
        foreach(var tip in recommendations){
            Entry(Suggestions,tip.Title,tip.Bytes,tip.Reason,"#EDA64E",()=>{
                if(tip.Title=="Корзина"){OpenBin(this,new());return;}
                var folder=s.Find(tip.Path)??s.Find(Path.GetDirectoryName(tip.Path)!);
                if(folder!=null)Browse(folder,tip.Path);
            });
        }
        if(Suggestions.Children.Count==0)Label(Suggestions,"Знакомых категорий для очистки на этом диске не найдено.");
        ScanInfo.Text=$"{s.At:dd.MM.yyyy HH:mm}   ·   {s.Folders.Count-1:N0} папок   ·   Закрыто {s.Root.Errors:N0}   ·   Ссылок пропущено {s.Root.Links:N0}   ·   Повторных файлов {s.Root.Repeated:N0}\nПо папкам {Fmt.Size(s.Root.Bytes)}. Разница с Windows включает служебные и недоступные данные.";
    }
    async void DriveChanged(object sender,SelectionChangedEventArgs e){
        if(!IsLoaded||Drives.SelectedItem is not string v||scan!=null||v==volume)return;
        volume=v;await Run();
    }
    async void ClickScan(object sender,RoutedEventArgs e){
        if(scan!=null){scan.Cancel();ScanButton.IsEnabled=false;return;}
        await Run();
    }
    async Task Run(){
        if(scan!=null||cleaning)return;
        string? resume=current?.Full;
        scan=new CancellationTokenSource();
        var token=scan.Token;
        try{
            search.Stop();data=null;current=null;scanReady=false;ClearTree();SaveReport.IsEnabled=false;
            Summary();Space();
            ScanButton.Content="Остановить";Drives.IsEnabled=false;
            Activity.Visibility=Visibility.Visible;Activity.IsIndeterminate=true;
            Status.Text="Начинаю проверку "+volume;
            var progress=new Progress<ScanProgress>(p=>{
                if(scan==null||token.IsCancellationRequested||data!=null)return;
                RunText.Text=$"{p.Files:N0} файлов   ·   {Fmt.Size(p.Bytes)}";
                Status.Text=$"{p.Dirs:N0} папок   ·   {p.Path}";
            });
            var s=await Task.Run(()=>new Scanner().Read(volume,token,((IProgress<ScanProgress>)progress).Report),token);
            token.ThrowIfCancellationRequested();
            data=s;
            Space();Summary();BuildTree();
            if(resume!=null && s.Find(resume) is Node n)Jump(n);
            if(Explorer.Visibility==Visibility.Visible)Filter();
            Status.Text="Сохраняю локальный отчёт…";ScanButton.IsEnabled=false;
            string dest=reportFile;
            await Task.Run(()=>{
                Directory.CreateDirectory(Reports);
                string body=Report.Html(s,total,free);
                var tmp=dest+"."+Guid.NewGuid().ToString("N");
                File.WriteAllText(tmp,body);File.Move(tmp,dest,true);
            });
            SaveReport.IsEnabled=true;
            Status.Text=$"Готово   ·   {s.Root.Count:N0} файлов   ·   Закрытых папок {s.Root.Errors:N0}   ·   Отчёт сохранён в {dest}";
        }catch(OperationCanceledException){
            Status.Text=RunText.Text="Проверка остановлена";Paused("Нажми «Сканировать», чтобы начать заново.");
        }catch(Exception ex){
            Status.Text=(data==null?"Проверка прервана. ":"Не удалось сохранить отчёт. ")+ex.Message;
            if(data==null){RunText.Text="Ошибка";Paused(Status.Text);}
        }finally{
            Activity.IsIndeterminate=false;Activity.Visibility=Visibility.Collapsed;
            ScanButton.Content="Сканировать";ScanButton.IsEnabled=true;Drives.IsEnabled=true;
            scan.Dispose();scan=null;scanReady=data!=null;Selection();
            _=Task.Run(Scanner.ReleaseScratch);
        }
    }
    void Paused(string note){Totals.Children.Clear();Suggestions.Children.Clear();Label(Totals,note);ScanInfo.Text=note;}
    void ExportClick(object sender,RoutedEventArgs e){
        var dlg=new Microsoft.Win32.SaveFileDialog{FileName=$"DiskLens-{volume[0]}-{DateTime.Now:yyyy-MM-dd-HHmm}.html",Filter="Отчёт HTML|*.html"};
        if(dlg.ShowDialog(this)!=true)return;
        Try(()=>{File.Copy(reportFile,dlg.FileName,true);Status.Text="Отчёт сохранён   ·   "+dlg.FileName;});
    }
    void Try(Action a){try{a();}catch(Exception ex){MessageBox.Show(this,ex.Message,"DiskLens",MessageBoxButton.OK,MessageBoxImage.Warning);}}
    void OpenReports(object sender,RoutedEventArgs e)=>Try(()=>{Directory.CreateDirectory(Reports);Launch(Reports);});
    void OpenBin(object sender,RoutedEventArgs e)=>Try(()=>Launch("shell:RecycleBinFolder"));
    void OpenStorage(object sender,RoutedEventArgs e)=>Try(()=>Launch("ms-settings:storagesense"));
    static void Launch(string path)=>Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
}
