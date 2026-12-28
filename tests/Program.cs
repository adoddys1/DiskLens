using DiskLens;
using System.Runtime.InteropServices;
using System.Text;
using System.Diagnostics;
static void Check(bool ok,string message) {
    if(!ok) throw new Exception("FAIL: "+message);
    Console.WriteLine("OK "+message);
}
var root=Directory.CreateTempSubdirectory("DiskLensTests-").FullName;
var now=DateTime.UtcNow;
string Make(string rel,int n=128){
    string dest=Path.Combine(root,rel); Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
    File.WriteAllBytes(dest,new byte[n]);
    File.SetCreationTimeUtc(dest,now.AddDays(-40)); File.SetLastWriteTimeUtc(dest,now.AddDays(-40));
    return dest;
}
var local=Path.Combine(root,"AppData","Local");
var stale=Make(@"AppData\Local\Temp\old.tmp",12288);
var fresh=Make(@"AppData\Local\Temp\fresh.tmp");
File.SetLastWriteTimeUtc(fresh,now);
var work=Make(@"AppData\Local\Temp\opencode\work.tmp");
var save=Make(@"AppData\Roaming\.minecraft\saves\world\level.dat");
var game=Make(@"AppData\Roaming\.minecraft\logs\latest.log");
var doc=Make(@"AppData\Local\Temp\project.docx");
var cache=Make(@"AppData\Local\D3DSCache\shader.bin");
var linked=Make(@"AppData\Local\Temp\linked.tmp");
var locked=Make(@"AppData\Local\Temp\locked.tmp");
var alias=Path.Combine(root,"second.bin");
Check(CreateHardLink(alias,linked,IntPtr.Zero),"create hard link fixture");
var config=new Options();
Check(!config.Auto && !config.Due(now),"auto cleanup starts disabled");
config.Auto=true; config.Last=now.AddDays(-2); config.Selected=["temp"];
Check(!config.Due(now),"no early run");
config.Last=now.AddDays(-3); Check(config.Due(now),"three-day interval");
Check(!Guard.Manual(root,root),"profile root protected");
Check(!Guard.Manual(Path.Combine(root,"AppData"),root),"AppData protected");
Check(!Guard.Manual(save,root),"world protected");
Check(!Guard.Manual(Path.Combine(root,@"AppData\Roaming\.minecraft"),root),"entire game protected");
Check(Guard.Manual(game,root),"game log selectable manually");
Check(!Guard.Manual(Environment.SystemDirectory,root),"Windows system protected");
Check(!Guard.Manual(Path.Combine(Path.GetDirectoryName(root)!,"foreign"),root),"outside scope protected");
var policy=new Cleaner(local);
using(var handle=File.Open(locked,FileMode.Open,FileAccess.Read,FileShare.None)){
    var preview=policy.List(["temp","unknown","..\\.."],14,now);
    Check(preview.Count==1 && preview[0].Path==stale,"only eligible top-level old temporary files");
    Check(File.Exists(stale),"preview never deletes");
    Check(policy.List(["directx"],14,now).Single().Path==cache,"only chosen cache");
    File.AppendAllText(stale,"changed");
    Check(!policy.Remove(preview[0],14,now) && File.Exists(stale),"changed file protected");
    Check(!policy.Remove(preview[0] with {Path=doc},14,now),"other extensions protected");
    Check(!policy.Remove(preview[0] with {Path=work},14,now),"nested folder protected");
    var file=policy.List(["directx"],14,now).Single();
    Check(policy.Remove(file,14,now) && !File.Exists(cache),"old cache removed only in test tree");
    Check(new[]{fresh,save,work,doc,linked,locked}.All(File.Exists),"protected data retained");
}
var scan=new Scanner().Read(root,CancellationToken.None,_=>{});
Check(scan.Duplicates==1,"hard links counted once");
Check(scan.Root.Count==8 && scan.Root.Errors==0,"all distinct files scanned");
Check(scan.Folders.Any(x=>x.Name==".minecraft"),"dot directories visible");
Check(scan.Root.Bytes>0 && scan.Root.Bytes==scan.Folders.Sum(x=>x.Own),"tree totals consistent");
Check(Scanner.Files(Path.GetDirectoryName(save)!).Any(x=>x.Name=="level.dat"),"small files visible");
using var cancel=new CancellationTokenSource();
cancel.Cancel();
try{new Scanner().Read(root,cancel.Token,_=>{});throw new Exception("scan did not cancel");}
catch(OperationCanceledException){Check(true,"scan cancellation");}
var report=Report.Html(scan,1000000000,1234567);
Check(report.Contains(".minecraft") && report.Contains("DiskLens"),"portable report has nested folders");
var testPath=Make(@"Downloads\DemoPack\folder.bin",4096);
Make(@"Documents\DemoPack\folder.bin",4096);
var second=new Scanner().Read(root,CancellationToken.None,_=>{});
Check(Advice.Similar(second,1).Count()==1,"matching folders become one review item");
Check(!Guard.Manual(Path.Combine(root,@"Downloads\DemoPack"),root+"2"),"profile prefix cannot escape");
Check(!policy.List(["temp"],0,now).Any(),"invalid age never broadens scope");
Check(Guard.Manual(testPath,root),"manual review of download supported");
var data=Make(@"AppData\Roaming\.minecraft\config\settings.json");
Check(!Guard.Manual(data,root),"Minecraft settings protected");
if(args.Length>0 && args[0]=="--scan"){
    var watch=Stopwatch.StartNew();
    var real=new Scanner().Read(Path.GetPathRoot(root)!,CancellationToken.None,_=>{});
    Console.WriteLine($"{real.Folders.Count} dirs, {real.Root.Count} files, {real.Root.Errors} inaccessible, {real.Root.Bytes} bytes in {watch.Elapsed.TotalSeconds:F1}s.");
    var html=Report.Html(real,1000L*Fmt.Gi,100L*Fmt.Gi);
    Console.WriteLine($"RAM before releasing scratch: {Environment.WorkingSet/Fmt.Mi} MiB, managed {GC.GetTotalMemory(false)/Fmt.Mi} MiB");
    Scanner.ReleaseScratch();
    Console.WriteLine($"RAM after releasing scratch: {Environment.WorkingSet/Fmt.Mi} MiB, managed {GC.GetTotalMemory(false)/Fmt.Mi} MiB");
    Check(html.Length>0 && real.Root.Count>0,"report and snapshot still available after compacting");
    GC.KeepAlive(real);
}
Console.WriteLine("Tests passed");
[DllImport("kernel32",CharSet=CharSet.Unicode,EntryPoint="CreateHardLinkW")]
static extern bool CreateHardLink(string name,string existing,IntPtr reserved);
