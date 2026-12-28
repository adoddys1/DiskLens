using System;
using System.IO;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace DiskLens;

public sealed class Options {
    public bool Auto {get;set;}
    public int Interval {get;set;}=3;
    public int Age {get;set;}=14;
    public string[] Selected {get;set;}=[];
    public DateTime Last {get;set;}
    public string Activity {get;set;}="Автоочистка ещё не выполнялась.";
    public static string Storage => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DiskLens");
    static string FilePath=>Path.Combine(Storage,"options.json");
    public bool Due(DateTime now)=>Auto && Selected.Length>0 && Last!=default && now-Last>=TimeSpan.FromDays(Interval);
    public static Options Load(){
        try{
            var o=JsonSerializer.Deserialize<Options>(File.ReadAllText(FilePath))!;
            o.Selected=Cleaner.Rules.Where(r=>o.Selected?.Contains(r.Id)==true).Select(r=>r.Id).ToArray();
            if(o.Interval is not (1 or 3 or 7 or 14 or 30) || o.Age is not (14 or 30 or 60) || o.Selected.Length==0)o.Auto=false;
            return o;
        }catch{return new();}
    }
    public void Save(){
        Directory.CreateDirectory(Storage);
        var tmp=FilePath+"."+Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp,JsonSerializer.Serialize(this));
        File.Move(tmp,FilePath,true);
    }
}
public static class Guard {
    public static string Profile { get; }=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static bool Under(string path,string parent)=>path.StartsWith(Path.TrimEndingDirectorySeparator(parent)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    public static bool Plain(string path){
        try {
            for(string? p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))
                if((File.GetAttributes(p)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)return false;
            return true;
        }catch{return false;}
    }
    static readonly HashSet<string> Sensitive=new(StringComparer.OrdinalIgnoreCase){
        "saves","backups","worlds","savegames","saved games","userdata","wallets","passwords","credentials","profiles","tdata",".git",".ssh",".gnupg",".aws",".minecraft","PrismLauncher","instances","Microsoft","Windows","WindowsApps","Packages","DiskLens","Programs","OneDrive",".codex","opencode","Local Settings","Google","Mozilla","Discord","steamapps","Steam","AppData","LocalLow","Roaming","Local",".android",".gradle","System Volume Information","$Recycle.Bin"
    };
    public static bool BlockedName(string s)=>Sensitive.Contains(s) || s.StartsWith("OneDrive - ",StringComparison.OrdinalIgnoreCase);
    public static bool Manual(string path,string? profile=null){
        try{
            profile??=Profile;
            string p=Path.GetFullPath(path);
            if(!Under(p,profile)||!Plain(p)||p.Contains('*')||p.Contains('?')||p[2..].Contains(':'))return false;
            if((File.GetAttributes(p)&FileAttributes.System)!=0)return false;
            string[] parts=Path.GetRelativePath(profile,p).Split('\\');
            if(parts.Length<2||parts.Any(x=>x.TrimEnd('.',' ')!=x))return false;
            if(parts[0].Equals("AppData",StringComparison.OrdinalIgnoreCase) && parts.Length<4)return false;
            if(BlockedName(parts[^1]))return false;
            if(parts.Any(x=>x.Equals(".minecraft",StringComparison.OrdinalIgnoreCase)||x.Equals("minecraft",StringComparison.OrdinalIgnoreCase))
                && parts.Any(x=>x.ToLowerInvariant() is "config" or "options.txt" or "servers.dat" or "level.dat" or "screenshots"))return false;
            return !parts.Any(x=>x.ToLowerInvariant() is "saves" or "backups" or "worlds" or "savegames" or "saved games" or ".git" or ".ssh" or ".aws" or ".gnupg" or ".codex" or "tdata" or "userdata" or "disklens" or "programs" or "packages" or "windows" or "microsoft" or "opencode" or "credentials" or "wallets" or "onedrive" || x.StartsWith("OneDrive - ",StringComparison.OrdinalIgnoreCase));
        }catch{return false;}
    }
}

public record Rule(string Id,string Title,string Sub,string[] Extensions);
public record Candidate(string Id,string Path,long Bytes,long Modified,ulong FileId,uint Volume){
    public string Size=>Fmt.Size(Bytes);
    public string Date=>DateTime.FromFileTime(Modified).ToString("dd.MM.yyyy");
}
public sealed class Cleaner(string local){
    // No configurable path or wildcard can enter the automatic cleanup scope.
    public static readonly Rule[] Rules=[
        new("temp","Временные файлы · только .tmp","Temp",[".tmp"]),
        new("directx","Кэш шейдеров DirectX","D3DSCache",[".bin",".idx",".cache"]),
        new("dx","Кэш NVIDIA DirectX",@"NVIDIA\DXCache",[".bin",".toc"]),
        new("gl","Кэш NVIDIA OpenGL",@"NVIDIA\GLCache",[".bin",".toc"]),
        new("chrome","Кэш Chrome · Default",@"Google\Chrome\User Data\Default\Cache\Cache_Data",[]),
        new("edge","Кэш Edge · Default",@"Microsoft\Edge\User Data\Default\Cache\Cache_Data",[]),
        new("discord","Кэш Discord",@"..\Roaming\discord\Cache\Cache_Data",[])
    ];
    public string Folder(Rule r)=>Path.GetFullPath(Path.Combine(local,r.Sub));
    public List<Candidate> List(string[] selected,int days,DateTime now){
        var items=new List<Candidate>();
        foreach(var r in Rules.Where(r=>selected.Contains(r.Id))){
            var dir=Folder(r);
            if(!Directory.Exists(dir)||!Guard.Plain(dir))continue;
            try{
                foreach(var f in Directory.EnumerateFiles(dir)){
                    var item=Inspect(f,r,days,now,null);
                    if(item!=null)items.Add(item);
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
        return items.OrderByDescending(c=>c.Bytes).ToList();
    }
    public bool Remove(Candidate c,int days,DateTime now){
        Rule? r=Rules.FirstOrDefault(x=>x.Id==c.Id);
        return r!=null && Inspect(c.Path,r,days,now,c)!=null;
    }
    Candidate? Inspect(string f,Rule r,int days,DateTime now,Candidate? expected){
        try{
            if(days is not(14 or 30 or 60) || !string.Equals(Path.GetDirectoryName(Path.GetFullPath(f)),Folder(r),StringComparison.OrdinalIgnoreCase))return null;
            var name=Path.GetFileName(f);
            if(name.Contains(':')||name.TrimEnd('.',' ')!=name)return null;
            if(r.Extensions.Length>0?!r.Extensions.Contains(Path.GetExtension(name),StringComparer.OrdinalIgnoreCase):
                !System.Text.RegularExpressions.Regex.IsMatch(name,@"^(f_[0-9a-f]{6,8}|[0-9a-f]{16}_[0-9s])$",System.Text.RegularExpressions.RegexOptions.IgnoreCase))return null;
            if(!Guard.Plain(f))return null;
            // Keep the exact file locked from identity check through disposition.
            using var h=CreateFileW(f,0x10080,0,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
            if(h.IsInvalid||!GetFileInformationByHandle(h,out var s) || s.Links!=1 || (s.Attr&0x1417)!=0)return null;
            var final=new StringBuilder(32768);
            var n=GetFinalPathNameByHandleW(h,final,(uint)final.Capacity,0);
            if(n==0||n>=final.Capacity||!string.Equals(final.ToString(),@"\\?\"+Path.GetFullPath(f),StringComparison.OrdinalIgnoreCase))return null;
            var cutoff=now.ToUniversalTime().AddDays(-days).ToFileTimeUtc();
            long modified=(long)s.WHigh<<32|s.WLow;
            if(modified>cutoff||((long)s.CHigh<<32|s.CLow)>cutoff)return null;
            var item=new Candidate(r.Id,f,(long)s.SizeHigh<<32|s.SizeLow,modified,(ulong)s.IdHigh<<32|s.IdLow,s.Volume);
            if(expected==null)return item;
            if(expected!=item)return null;
            int delete=1;
            return SetFileInformationByHandle(h,4,ref delete,4)?item:null;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){return null;}
    }
    [StructLayout(LayoutKind.Sequential)]struct FileInfoNative {
        public uint Attr,CLow,CHigh,ALow,AHigh,WLow,WHigh,Volume,SizeHigh,SizeLow,Links,IdHigh,IdLow;
    }
    [DllImport("kernel32",CharSet=CharSet.Unicode)]static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32")]static extern bool GetFileInformationByHandle(SafeFileHandle h,out FileInfoNative info);
    [DllImport("kernel32",CharSet=CharSet.Unicode)]static extern uint GetFinalPathNameByHandleW(SafeFileHandle h,StringBuilder path,uint size,uint flags);
    [DllImport("kernel32")]static extern bool SetFileInformationByHandle(SafeFileHandle h,int cls,ref int info,int size);
}
