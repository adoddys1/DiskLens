using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace DiskLens;

public static class Fmt{
    public const long Gi=1073741824,Mi=1048576;
    public static string Size(long bytes)=> bytes>=Gi?$"{bytes/(double)Gi:N2} ГиБ":bytes>=Mi?$"{bytes/(double)Mi:N1} МиБ":bytes>=1024?$"{bytes/1024d:N1} КиБ":$"{bytes:N0} Б";
    public static string Date(long value)=>value is >0 and <2650467743999999999 ? DateTime.FromFileTime(value).ToString("dd.MM.yyyy"):"—";
}
public sealed class Node(string name,Node? parent){
    public string Name {get;}=name;
    public Node? Parent {get;}=parent;
    public List<Node> Children {get;}=[];
    public long Bytes, Own, MaxWrite;
    public int Count, Errors, Links, Repeated, Id;
    public bool Denied;
    public bool Sensitive;
    public string Full=>Parent==null?Name:Path.Combine(Parent.Full,Name);
    public string Title=>Name+"    "+(Denied?"Закрыто":Fmt.Size(Bytes));
}
public record FileRow(string Name,long Bytes,long Modified,Node? Parent=null){
    public string Full=>Parent==null?Name:Path.Combine(Parent.Full,Name);
}
public sealed class Snapshot(Node root){
    public Node Root {get;}=root;
    public List<Node> Folders {get;}=[];
    public List<FileRow> Large {get;}=[];
    public HashSet<string> RepeatedPaths {get;}=new(StringComparer.OrdinalIgnoreCase);
    public DateTime At {get;set;}
    public int Duplicates=>Root.Repeated;
    public Node? Find(string target){
        var rel=Path.GetRelativePath(Root.Full,target);
        Node? n=Root;
        if(rel==".")return n;
        foreach(var part in rel.Split('\\')){
            n=n.Children.FirstOrDefault(x=>x.Name.Equals(part,StringComparison.OrdinalIgnoreCase));
            if(n==null)return null;
        }
        return n;
    }
}
public record ScanProgress(int Dirs,int Files,long Bytes,string Path);

public sealed class Scanner{
    // Drop temporary file ID tables and report buffers after each complete scan.
    public static void ReleaseScratch()=>GC.Collect(GC.MaxGeneration,GCCollectionMode.Aggressive,true,true);
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32",SetLastError=true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int cl,IntPtr buffer,uint size);
    const int BufferSize=65536;
    record struct Entry(string Name,int Attr,long Id,long Alloc,long Write);
    static int Visit(string path,IntPtr buf,Action<Entry> add){
        using var h=CreateFileW(@"\\?\"+path,1,7,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
        if(h.IsInvalid)return Marshal.GetLastWin32Error();
        int cl=11;
        for(;;){
            if(!GetFileInformationByHandleEx(h,cl,buf,BufferSize)){
                int w=Marshal.GetLastWin32Error();
                return w is 2 or 18?0:w;
            }
            cl=10;
            int pos=0;
            while(true){
                var p=buf+pos;
                int next=Marshal.ReadInt32(p,0),length=Marshal.ReadInt32(p,60);
                if(length<0||length>BufferSize-104-pos||length%2!=0)return 13;
                string item=Marshal.PtrToStringUni(p+104,length/2)!;
                if(item!="."&&item!="..")
                    add(new(item,Marshal.ReadInt32(p,56),Marshal.ReadInt64(p,96),Math.Max(0,Marshal.ReadInt64(p,48)),Marshal.ReadInt64(p,24)));
                if(next==0)break;
                if(next<104||next>BufferSize-pos-104)return 13;
                pos+=next;
            }
        }
    }
    public static List<FileRow> Files(string dir,Node? parent=null){
        IntPtr buf=Marshal.AllocHGlobal(BufferSize);
        try{
            var list=new List<FileRow>();
            int result=Visit(dir,buf,e=>{if((e.Attr&0x410)==0)list.Add(new(e.Name,e.Alloc,e.Write,parent));});
            if(result!=0)throw new IOException(new System.ComponentModel.Win32Exception(result).Message);
            return list;
        }finally{Marshal.FreeHGlobal(buf);}
    }
    static int Rank(string name)=>name switch{"Windows" or "System32"=>-2,"WinSxS"=>3,"Users"=>1,_=>0};
    public Snapshot Read(string path,CancellationToken cancel,Action<ScanProgress> progress){
        var buf=Marshal.AllocHGlobal(BufferSize);
        var ids=new HashSet<long>();
        var timer=Stopwatch.StartNew();
        int files=0;long sum=0;
        var snap=new Snapshot(new Node(Path.GetFullPath(path),null));
        void Scan(Node node,string dir,int depth){
            cancel.ThrowIfCancellationRequested();
            node.Id=snap.Folders.Count;
            snap.Folders.Add(node);
            if(timer.ElapsedMilliseconds>180){
                progress(new(snap.Folders.Count,files,sum,dir));
                timer.Restart();
            }
            int code=depth>300?206:Visit(dir,buf,e=>{
                if((e.Attr&0x400)!=0){node.Links++;return;}
                if((e.Attr&16)!=0){
                    node.Children.Add(new Node(e.Name,node));
                    if(Guard.BlockedName(e.Name))node.Sensitive=true;
                    return;
                }
                if(e.Id!=0&&!ids.Add(e.Id)){
                    node.Repeated++;
                    if(Guard.Under(dir,Guard.Profile))snap.RepeatedPaths.Add(Path.Combine(dir,e.Name));
                    return;
                }
                if(e.Name.Equals("level.dat",StringComparison.OrdinalIgnoreCase))node.Sensitive=true;
                files++;
                sum+=e.Alloc;
                node.Count++;
                node.Own+=e.Alloc;
                node.MaxWrite=Math.Max(node.MaxWrite,e.Write);
                if(e.Alloc>=4*Fmt.Mi)snap.Large.Add(new(e.Name,e.Alloc,e.Write,node));
            });
            if(code!=0){
                if(node.Parent==null)throw new IOException(new System.ComponentModel.Win32Exception(code).Message);
                node.Errors++;node.Denied=true;
            }
            node.Bytes=node.Own;
            if(depth<2)node.Children.Sort((x,y)=>Rank(x.Name).CompareTo(Rank(y.Name)));
            foreach(var sub in node.Children){
                Scan(sub,Path.Combine(dir,sub.Name),depth+1);
                node.Bytes+=sub.Bytes;node.Count+=sub.Count;node.Errors+=sub.Errors;
                node.Repeated+=sub.Repeated;node.Links+=sub.Links;
                node.Sensitive|=sub.Sensitive;
                node.MaxWrite=Math.Max(node.MaxWrite,sub.MaxWrite);
            }
            node.Children.Sort((x,y)=>y.Bytes.CompareTo(x.Bytes));
        }
        try{
            Scan(snap.Root,snap.Root.Name,0);
            snap.Large.Sort((a,b)=>b.Bytes.CompareTo(a.Bytes));
            snap.At=DateTime.Now;
            return snap;
        }finally{Marshal.FreeHGlobal(buf);}
    }
}
