using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Diagnostics;

namespace DiskLens;

public partial class MainWindow{
    sealed record Row(string Name,string Full,long Bytes,Node? Folder,long Write=0,bool Duplicate=false){
        public string Size=>Folder?.Denied==true?"нет доступа":Duplicate?"ссылка":Fmt.Size(Bytes);
        public string Details=>Folder==null?Fmt.Date(Write):Folder.Denied?"Закрыто":Folder.Errors>0?"Частично":$"{Folder.Count:N0} файлов";
        public string Icon=>Folder==null?"\uE8A5":"\uE8B7";
        public static Row Dir(Node n)=>new(n.Name,n.Full,n.Bytes,n);
        public static Row Item(FileRow f,Snapshot s)=>new(f.Name,f.Full,f.Bytes,null,f.Modified,s.RepeatedPaths.Contains(f.Full));
    }
    bool big,selecting,scanReady;
    int viewVersion;
    Node? current;
    Row? picked=>Contents.SelectedItem as Row;
    void ClearTree(){
        ++viewVersion;
        Contents.ItemsSource=null;FolderTree.Items.Clear();Location.Text="Нет текущего снимка";Counts.Text="Дождись завершения сканирования.";Selection();
    }
    TreeViewItem Branch(Node n){
        var item=new TreeViewItem{Header=n.Name,DataContext=n,ToolTip=n.Title};
        if(n.Children.Count>0)item.Items.Add("…");
        item.Expanded+=(_,e)=>{if(e.OriginalSource==item)Populate(item);};
        return item;
    }
    void Populate(TreeViewItem item){
        if(item.Items.Count==0||item.Items[0] is not string)return;
        item.Items.Clear();foreach(var sub in ((Node)item.DataContext).Children)item.Items.Add(Branch(sub));
    }
    void BuildTree(){
        if(data==null)return;
        current=data.Root;
        FolderTree.Items.Clear();var root=Branch(current);FolderTree.Items.Add(root);
        Populate(root);root.IsExpanded=true;
        selecting=true;root.IsSelected=true;selecting=false;
    }
    void Browse(Node folder,string? select=null){
        Page(TreeNav);Jump(folder,select);
    }
    void Jump(Node folder,string? select=null){
        if(FolderTree.Items.Count==0||big)return;
        var stack=new Stack<Node>();
        for(Node? n=folder;n?.Parent!=null;n=n.Parent)stack.Push(n);
        var branch=(TreeViewItem)FolderTree.Items[0];
        while(stack.Count>0){
            Populate(branch);branch.IsExpanded=true;
            var target=stack.Pop();
            branch=branch.Items.Cast<TreeViewItem>().First(x=>x.DataContext==target);
        }
        selecting=true;
        branch.IsSelected=true;branch.IsExpanded=true;branch.BringIntoView();
        selecting=false;current=folder;Query.Clear();search.Stop();Filter(select);
    }
    void TreeSelection(object sender,RoutedPropertyChangedEventArgs<object> e){
        if(selecting||big||e.NewValue is not TreeViewItem t||t.DataContext is not Node n)return;
        current=n;Query.Clear();search.Stop();Filter();
    }
    void ResetSearch(object sender,RoutedEventArgs e){Query.Clear();search.Stop();Filter();}
    void SearchChanged(object sender,TextChangedEventArgs e){
        if(!IsInitialized)return;
        Hint.Visibility=string.IsNullOrEmpty(Query.Text)?Visibility.Visible:Visibility.Collapsed;
        search.Stop();search.Start();
    }
    async void Filter(string? select=null){
        var version=++viewVersion;
        var s=data;var folder=current;
        Contents.ItemsSource=null;Selection();
        if(s==null||folder==null)return;
        string q=Query.Text.Trim();
        bool files=big;
        Location.Text=files?"Файлы от 4 МиБ · весь диск":q.Length>0?"Поиск папок на диске":folder.Full;
        Counts.Text="Читаю список…";
        try{
            var results=await Task.Run(()=>{
                if(files)return s.Large.Where(f=>q.Length==0||f.Full.Contains(q,StringComparison.OrdinalIgnoreCase)).Select(f=>Row.Item(f,s)).ToList();
                if(q.Length!=0)return s.Folders.Where(d=>(q.Contains('\\')?d.Full:d.Name).Contains(q,StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(x=>x.Bytes).Select(Row.Dir).ToList();
                var list=folder.Children.Select(Row.Dir).ToList();
                if(!folder.Denied)list.AddRange(Scanner.Files(folder.Full,folder).OrderByDescending(f=>f.Bytes).Select(f=>Row.Item(f,s)));
                return list;
            });
            if(version!=viewVersion)return;
            Counts.Text=files||q.Length!=0?$"Найдено {results.Count:N0}   ·   Двойной щелчок открывает папку":
                folder.Denied?"Нет доступа к содержимому.":$"Всего {Fmt.Size(folder.Bytes)}   ·   В самой папке {Fmt.Size(folder.Own)}   ·   Подпапок {folder.Children.Count:N0}"+(folder.Errors>0?$"   ·   Закрыто {folder.Errors:N0}":"");
            Contents.ItemsSource=results;
            if(select!=null&&results.FirstOrDefault(x=>x.Full.Equals(select,StringComparison.OrdinalIgnoreCase)) is Row row){
                Contents.SelectedItem=row;Contents.ScrollIntoView(row);
            }
            Selection();
        }catch(Exception ex){if(version==viewVersion)Counts.Text=ex.Message;}
    }
    void GoUp(object sender,RoutedEventArgs e){if(current?.Parent is Node n)Jump(n,current.Full);else ResetSearch(sender,e);}
    void RowSelected(object sender,SelectionChangedEventArgs e)=>Selection();
    void RowDoubleClick(object sender,MouseButtonEventArgs e){
        if(e.OriginalSource is DependencyObject obj && ItemsControl.ContainerFromElement(Contents,obj) is DataGridRow)OpenCurrent(sender,e);
    }
    void RowKey(object sender,KeyEventArgs e){if(e.Key==System.Windows.Input.Key.Enter){e.Handled=true;OpenCurrent(sender,e);}}
    void OpenCurrent(object sender,RoutedEventArgs e){
        var row=picked;if(row==null||data==null)return;
        if(row.Folder!=null)Jump(row.Folder);
        else if(data.Find(Path.GetDirectoryName(row.Full)!) is Node n)Browse(n,row.Full);
    }
    void CopySelected(object sender,RoutedEventArgs e){
        if(picked!=null)Try(()=>{Clipboard.SetText(picked.Full);Status.Text="Путь скопирован.";});
    }
    void ShowItem(object sender,RoutedEventArgs e){
        if(picked is not Row row)return;
        Try(()=>Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),"/select,\""+row.Full+"\""){UseShellExecute=false}));
    }
    static bool Allowed(Row row)=>!row.Duplicate && Guard.Manual(row.Full)
        && row.Folder is not {Sensitive:true} and not {Links:>0} and not {Errors:>0} and not {Repeated:>0};
    void Selection(){
        if(!IsInitialized)return;
        var r=picked;
        bool okay=r!=null&&Allowed(r);
        GoButton.IsEnabled=CopyPath.IsEnabled=Reveal.IsEnabled=r!=null;
        Trash.IsEnabled=scanReady&&okay&&!cleaning;
        ChosenPath.Text=r?.Full??"Выдели файл или папку в таблице";
        Warning.Text=r==null?"Двойной щелчок раскрывает папку. Для очистки выбери конкретную строку.":
        !okay?"Защищено. Системные и общие каталоги, профили, сохранения, ссылки и папки с закрытыми данными нельзя удалить здесь.":
        r.Full.Contains(@"\AppData\",StringComparison.OrdinalIgnoreCase)?"Данные приложения. Закрой программу и проверь, нет ли настроек, проектов или сохранений.":
        r.Full.Contains(@"\Downloads\",StringComparison.OrdinalIgnoreCase)?"Загрузки могут содержать единственную копию файла. Проверь её перед удалением.":
        "Проверь, что у тебя есть копия нужных данных. Перенос в Корзину сразу не освобождает место.";
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct ShellOp{
        public IntPtr hwnd;
        public uint func;
        [MarshalAs(UnmanagedType.LPWStr)]public string from;
        public IntPtr to;
        public ushort flags;
        [MarshalAs(UnmanagedType.Bool)]public bool aborted;
        public IntPtr mappings;
        public IntPtr title;
    }
    [DllImport("shell32",CharSet=CharSet.Unicode)]static extern int SHFileOperationW(ref ShellOp op);

    async void Recycle(object sender,RoutedEventArgs e){
        if(picked is not Row row || !Allowed(row)||scan!=null||cleaning)return;
        string note=row.Folder==null?"Один файл":$"Вся папка, включая {row.Folder.Count:N0} файлов и все подпапки";
        if(!Confirm($"{row.Full}\n\n{note}   ·   {row.Size}\n\n{Warning.Text}\n\nЕсли Windows предложит безвозвратное удаление, выбери отмену.","Переместить в Корзину?"))return;
        cleaning=true;ScanButton.IsEnabled=Drives.IsEnabled=Trash.IsEnabled=false;
        try{
            Status.Text="Повторно проверяю выбранный путь…";
            if(row.Folder!=null){
                var fresh=await Task.Run(()=>new Scanner().Read(row.Full,CancellationToken.None,_=>{}));
                if(fresh.Root.Sensitive||fresh.Root.Links+fresh.Root.Errors+fresh.Duplicates!=0||fresh.Root.Count!=row.Folder.Count||fresh.Root.Bytes!=row.Bytes||fresh.Root.MaxWrite!=row.Folder.MaxWrite)
                    throw new IOException("Содержимое изменилось или содержит защищённые данные. Операция отменена.");
            }else if(!File.Exists(row.Full)||File.GetLastWriteTimeUtc(row.Full).ToFileTimeUtc()!=row.Write)throw new IOException("Файл изменился. Просканируй диск заново.");
            if(!Allowed(row)||row.Full.Length>=248)throw new IOException("Путь изменился, защищён или слишком длинный для Корзины.");
            // FOF_ALLOWUNDO | FOF_WANTNUKEWARNING | FOF_NORECURSEREPARSE. Keep Shell confirmation UI enabled.
            var op=new ShellOp{hwnd=new WindowInteropHelper(this).Handle,func=3,from=row.Full+"\0\0",flags=0xC040};
            int code=SHFileOperationW(ref op);
            if(code!=0||op.aborted)throw new IOException("Операция отменена или недоступна. Проверь содержимое папки.");
        }catch(Exception ex){Status.Text=ex.Message;MessageBox.Show(this,ex.Message,"DiskLens");return;}
        finally{cleaning=false;ScanButton.IsEnabled=Drives.IsEnabled=true;Selection();}
        await Run();
    }
}
