using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Forms=System.Windows.Forms;

namespace DiskLens;

public partial class MainWindow{
    const string Key=@"Software\Microsoft\Windows\CurrentVersion\Run";
    static string Autorun=>"\""+Environment.ProcessPath+"\" --startup";
    readonly Cleaner cleaner=new(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    readonly List<CheckBox> boxes=[];
    readonly Forms.NotifyIcon tray=new();
    List<Candidate> preview=[];
    bool cleaning,exiting;
    int previewAge;
    string[] PickRules()=>boxes.Where(b=>b.IsChecked==true).Select(b=>(string)b.Tag).ToArray();
    bool Confirm(string message,string caption)=>MessageBox.Show(this,message,caption,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
    bool IsStartup(){
        try{return string.Equals(Registry.CurrentUser.OpenSubKey(Key)?.GetValue("DiskLens") as string,Autorun,StringComparison.OrdinalIgnoreCase);}
        catch{return false;}
    }
    void StartupClick(object sender,RoutedEventArgs e){
        Try(()=>{
            using var k=Registry.CurrentUser.CreateSubKey(Key);
            if(Startup.IsChecked==true)k.SetValue("DiskLens",Autorun);
            else if(IsStartup())k.DeleteValue("DiskLens",false);
        });
        Startup.IsChecked=IsStartup();
        Status.Text=Startup.IsChecked==true?"Автозапуск включён":"Автозапуск выключен";
    }
    void SetupActions(){
        Startup.IsChecked=IsStartup();
        StartupPath.Text="Путь запуска   ·   "+Environment.ProcessPath;
        FileAge.ItemsSource=new[]{14,30,60};FileAge.SelectedItem=options.Age;
        Period.ItemsSource=new[]{1,3,7,14,30};Period.SelectedItem=options.Interval;
        Schedule.IsChecked=options.Auto;
        foreach(var r in Cleaner.Rules){
            var cb=new CheckBox{Tag=r.Id,IsChecked=options.Selected.Contains(r.Id),ToolTip=cleaner.Folder(r),Content=r.Title};
            cb.Click+=RulesChanged;boxes.Add(cb);Categories.Children.Add(cb);
        }
        tray.Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)??System.Drawing.SystemIcons.Application;
        tray.Text="DiskLens";
        tray.DoubleClick+=(_,_)=>Wake();
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть DiskLens",null,(_,_)=>Wake());
        menu.Items.Add("Выйти",null,(_,_)=>ExitApp());
        tray.ContextMenuStrip=menu;
        Closing+=(_,e)=>{
            if(cleaning){e.Cancel=true;return;}
            if(!exiting&&options.Auto){
                e.Cancel=true;Hide();tray.Visible=true;
                tray.ShowBalloonTip(2200,"DiskLens","Расписание активно. Для выхода используй меню значка.",Forms.ToolTipIcon.Info);
                return;
            }
            timer.Stop();scan?.Cancel();tray.Visible=false;tray.Dispose();
        };
        State();
    }
    void ExitClick(object sender,RoutedEventArgs e)=>ExitApp();
    void ExitApp(){if(!cleaning){exiting=true;Close();}}
    void State(){
        tray.Visible=options.Auto;
        string state=options.Auto?$"Автоочистка · {options.Interval} дн.":"Автоочистка выкл.";
        AutoState.Text=state;
        ConfigStatus.Text=state;
        LastRun.Text=(options.Auto?"Следующая проверка   ·   "+options.Last.AddDays(options.Interval).ToLocalTime().ToString("dd.MM.yyyy HH:mm")+"\n":"")+options.Activity;
    }
    void RulesChanged(object sender,RoutedEventArgs e){
        if(!IsInitialized)return;
        preview=[];Candidates.ItemsSource=null;Candidates.Visibility=Visibility.Collapsed;ClearButton.IsEnabled=false;
        PreviewNote.Text="Для просмотра нажми «Проверить файлы». Расписание изменится только после сохранения.";
    }
    void Busy(bool busy){
        cleaning=busy;
        PreviewButton.IsEnabled=!busy;
        foreach(var b in boxes)b.IsEnabled=!busy;
        FileAge.IsEnabled=Schedule.IsEnabled=Period.IsEnabled=!busy;
        ClearButton.IsEnabled=!busy&&preview.Count>0;
        if(scan==null)Drives.IsEnabled=ScanButton.IsEnabled=!busy;
        Selection();
    }
    async void PreviewClick(object sender,RoutedEventArgs e){
        if(cleaning)return;
        var ids=PickRules();if(ids.Length==0){PreviewNote.Text="Сначала отметь хотя бы одну категорию.";return;}
        previewAge=(int)FileAge.SelectedItem;
        Busy(true);PreviewNote.Text="Проверяю возраст файлов и доступ к ним…";
        try{
            preview=await Task.Run(()=>cleaner.List(ids,previewAge,DateTime.UtcNow));
            Candidates.ItemsSource=preview;Candidates.Visibility=preview.Count>0?Visibility.Visible:Visibility.Collapsed;
            PreviewNote.Text=preview.Count==0?"Подходящих старых файлов нет. Занятые и защищённые файлы пропущены.":
                $"{preview.Count:N0} файлов   ·   {Fmt.Size(preview.Sum(c=>c.Bytes))}. Удаление применяется ко всему списку, без Корзины.";
        }catch(Exception ex){PreviewNote.Text=ex.Message;}
        finally{Busy(false);}
    }
    async Task<string> RemoveSafe(List<Candidate> list,int days){
        return await Task.Run(()=>{
            long bytes=0;int done=0;
            foreach(var item in list)if(cleaner.Remove(item,days,DateTime.UtcNow)){done++;bytes+=item.Bytes;}
            return $"{DateTime.Now:dd.MM.yyyy HH:mm}   ·   Удалено {done:N0} файлов ({Fmt.Size(bytes)}). Пропущено {list.Count-done:N0}.";
        });
    }
    async void CleanClick(object sender,RoutedEventArgs e){
        if(cleaning||preview.Count==0)return;
        if(scan!=null){MessageBox.Show(this,"Дождись завершения сканирования или останови его.");return;}
        if(!Confirm($"Безвозвратно удалить весь список из {preview.Count:N0} файлов ({Fmt.Size(preview.Sum(c=>c.Bytes))}) старше {previewAge} дней?\n\nВ Корзине их не будет. Занятые и изменённые файлы пропускаются.","Очистка кэшей"))return;
        Busy(true);
        try{
            string result=await RemoveSafe(preview,previewAge);
            RulesChanged(this,new());PreviewNote.Text=result;
        }catch(Exception ex){PreviewNote.Text=ex.Message;}
        finally{Busy(false);}
        await Run();
    }
    void SaveSchedule(object sender,RoutedEventArgs e){
        if(cleaning)return;
        bool enable=Schedule.IsChecked==true;
        var chosen=PickRules();
        if(enable&&chosen.Length==0){MessageBox.Show(this,"Выбери категории для расписания.");return;}
        var days=(int)FileAge.SelectedItem;var interval=(int)Period.SelectedItem;
        string names=string.Join("\n",Cleaner.Rules.Where(r=>chosen.Contains(r.Id)).Select(r=>"• "+r.Title));
        if(enable&&!Confirm($"Каждые {interval} сут. DiskLens будет без Корзины удалять подходящие файлы старше {days} дней.\n\n{names}\n\nПервый запуск через {interval} сут. Для отключения сними отметку и сохрани расписание.","Включить автоматическую очистку?"))return;
        var copy=new Options{Auto=enable,Interval=interval,Selected=chosen,Age=days,Last=DateTime.UtcNow,Activity=options.Activity};
        Try(()=>{
            copy.Save();options.Auto=copy.Auto;options.Interval=interval;options.Selected=chosen;options.Age=days;options.Last=copy.Last;State();
            Status.Text=enable?"Расписание сохранено. Выбранные категории будут очищаться автоматически.":"Автоочистка отключена.";
        });
    }
    async Task Scheduled(){
        if(cleaning||scan!=null||!options.Due(DateTime.UtcNow))return;
        Busy(true);
        bool changed=false;
        try{
            options.Last=DateTime.UtcNow;
            options.Save();
            var items=await Task.Run(()=>cleaner.List(options.Selected,options.Age,DateTime.UtcNow));
            options.Activity=await RemoveSafe(items,options.Age);
            changed=items.Count>0;options.Save();
            if(tray.Visible)tray.ShowBalloonTip(3000,"DiskLens",options.Activity,Forms.ToolTipIcon.Info);
            RulesChanged(this,new());
        }catch(Exception ex){options.Activity="Ошибка автоочистки. "+ex.Message;}
        finally{Busy(false);State();}
        if(changed)await Run();
    }
}
