using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Net;
using System.IO.Compression;

namespace DiskLens;

public record Tip(string Title,string Path,long Bytes,string Reason);
public static class Advice{
    public static IEnumerable<Tip> Similar(Snapshot data,long threshold=256*Fmt.Mi){
        var matches=data.Folders.Where(d=>d.Parent!=null && d.Bytes>=threshold && d.Errors+d.Repeated+d.Links==0 &&
            d.Count>0 && !d.Full.Contains(@"\$Recycle.Bin\",StringComparison.OrdinalIgnoreCase) &&
            !d.Full.Contains(@"\Windows\",StringComparison.OrdinalIgnoreCase) && !d.Sensitive)
            .GroupBy(d=>(d.Name,d.Bytes,d.Count)).Where(g=>g.Count()>1).OrderByDescending(g=>g.Key.Bytes);
        var shown=new List<string>();
        foreach(var group in matches){
            var pair=group.OrderByDescending(x=>x.Full.Contains(@"\Downloads\",StringComparison.OrdinalIgnoreCase))
                .Where(x=>!shown.Any(prev=>Guard.Under(x.Full,prev))).Take(2).ToList();
            if(pair.Count<2)continue;
            shown.AddRange(pair.Select(n=>n.Full));
            yield return new Tip("Сравнить · "+group.Key.Name,pair[0].Full,group.Key.Bytes,
                $"Совпали имя, размер и число файлов. Содержимое не сверялось. Вторая папка — {pair[1].Full}");
        }
    }
    public static IEnumerable<Tip> For(Snapshot data){
        string home=Guard.Profile;
        var items=new List<Tip>();
        void Folder(string relative,string title,string hint){
            string path=Path.IsPathRooted(relative)?relative:Path.Combine(home,relative);
            Node? dir=data.Find(path);
            if(dir!=null && dir.Bytes>0)items.Add(new(title,path,dir.Bytes,hint));
        }
        var bin=Path.Combine(data.Root.Name,"$Recycle.Bin");
        Folder(bin,"Корзина","Проверь сохранения игр, фото и видео. Восстанови нужные файлы до очистки.");
        Folder(@"AppData\Local\Temp","Временные файлы","Внутри могут идти сборки. Используй выборочную очистку старых .tmp.");
        Folder(@"AppData\Local\CapCut\User Data\Cache","Кэш CapCut","Проверь проекты и очисти кэш в настройках CapCut.");
        Folder(@"AppData\Roaming\PrismLauncher","PrismLauncher","Проверь ненужные сборки. Сохрани миры из saves и backups.");
        Folder(@"AppData\Roaming\net.millida.launcher","Сборки Minecraft","Убирай неиспользуемые профили через лаунчер. Сохрани миры.");
        Folder(@"AppData\Roaming\.minecraft","Minecraft","Не удаляй папку игры целиком. Сохрани миры и настройки.");
        Folder(@"AppData\Roaming\Telegram Desktop","Telegram Desktop","Очищай кэш через настройки Telegram. Не трогай tdata.");
        Folder(@"Downloads\Telegram Desktop","Загрузки Telegram","Проверь вручную. Здесь могут быть единственные копии фотографий и документов.");
        Folder(@".gradle\caches","Кэш Gradle","Повторная сборка потребует загрузки зависимостей.");
        Folder(@"AppData\Local\NVIDIA\DXCache","Шейдеры NVIDIA","Кэш создаётся заново при запуске игр.");
        Folder(@"Videos","Видеозаписи","Просмотри крупные ролики перед переносом на другой носитель.");
        Folder(@"Desktop","Рабочий стол","Проверь распакованные приложения, модели и архивы. Сохрани рабочие проекты.");
        Folder(Path.Combine(data.Root.Name,@"Program Files (x86)\Steam\steamapps\common"),"Игры Steam","Управляй установленными играми через библиотеку Steam.");
        Folder(Path.Combine(data.Root.Name,@"ProgramData\BlueStacks_bgp64"),"BlueStacks","Виртуальные диски могут содержать прогресс игр. Управляй ими через эмулятор.");
        string downloads=Path.Combine(home,"Downloads");
        foreach(var f in data.Large.Where(f=>f.Bytes>=100*Fmt.Mi&&string.Equals(f.Parent?.Full,downloads,StringComparison.OrdinalIgnoreCase)
                && Path.GetExtension(f.Name).ToLowerInvariant() is ".zip" or ".rar" or ".7z" or ".exe" or ".msi" or ".apk").Take(10))
            items.Add(new(f.Name,f.Full,f.Bytes,"Загрузки. Убедись, что установщик или архив больше не нужен."));
        return Similar(data).Take(2).Concat(items.OrderByDescending(x=>x.Bytes));
    }
}
public static class Report {
    public static string Html(Snapshot s,long total,long free){
        using var buffer=new MemoryStream();
        using(var gz=new GZipStream(buffer,CompressionLevel.Fastest,true))
        using(var w=new Utf8JsonWriter(gz)){
            w.WriteStartArray();w.WriteStartArray();
            foreach(var d in s.Folders){
                w.WriteStartArray();w.WriteNumberValue(d.Parent?.Id??-1);w.WriteStringValue(d.Name);w.WriteNumberValue(d.Bytes);
                w.WriteNumberValue(d.Own);w.WriteNumberValue(d.Count);w.WriteNumberValue(d.Errors);w.WriteBooleanValue(d.Denied);w.WriteEndArray();
            }
            w.WriteEndArray();w.WriteStartArray();
            foreach(var f in s.Large){
                w.WriteStartArray();w.WriteNumberValue(f.Parent!.Id);w.WriteStringValue(f.Name);w.WriteNumberValue(f.Bytes);w.WriteEndArray();
            }
            w.WriteEndArray();w.WriteEndArray();
        }
        string E(string t)=>WebUtility.HtmlEncode(t);
        string Scale(long n)=>Math.Clamp(100d*n/Math.Max(total,1),0,100).ToString("F3",System.Globalization.CultureInfo.InvariantCulture);
        var summary=string.Concat(s.Root.Children.Where(c=>c.Bytes>0).Take(10).Select(c=>
            $"<div class='row'><b>{E(c.Name)}</b><strong>{Fmt.Size(c.Bytes)}</strong></div><i style='width:{Scale(c.Bytes)}%'></i>"));
        var tips=string.Concat(Advice.For(s).Take(12).Select(t=>
            $"<div class='row'><b>{E(t.Title)}</b><strong>{Fmt.Size(t.Bytes)}</strong></div><small>{E(t.Path)}</small><p>{E(t.Reason)}</p>"));
        var examples=string.Join("<br>",s.Folders.Where(d=>d.Name==".minecraft"||d.Name=="saves"||d.Name=="backups").Take(30).Select(d=>E(d.Full)));
        var unavailable=string.Join("<br>",s.Folders.Where(d=>d.Denied).Select(d=>E(d.Full)));
        return $$$"""
<!doctype html><html lang="ru"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline';style-src 'unsafe-inline';base-uri 'none'">
<title>DiskLens · {{{E(s.Root.Name)}}}</title>
<style>
*{box-sizing:border-box}body{font:15px/1.5 'Segoe UI',sans-serif;color:#142f43;background:#f2f6f8;max-width:1160px;margin:auto;padding:20px}header,section{padding:24px;border-radius:16px;background:white;margin:10px 0}header{background:#122f43;color:white}header b{color:#8ce4c5}h1{font-size:clamp(23px,3vw,34px);margin:10px 0}h2{font-size:20px;margin-top:0}button,select,input{font:inherit;padding:9px 13px;border:1px solid #ddd;background:white;border-radius:8px;max-width:100%}button{cursor:pointer;color:#006e61;font-weight:600}button:hover{background:#e2f6ed}input{width:50%}summary{cursor:pointer}i{height:6px;display:block;background:#00a788;border-radius:4px}small{color:#58707f;display:block;overflow-wrap:anywhere}p{margin-top:5px}.row{display:flex;justify-content:space-between;align-items:center;gap:14px;padding:10px 0 6px}.row>*:first-child{min-width:0;overflow-wrap:anywhere}strong{white-space:nowrap}main{display:grid;grid-template-columns:1fr 1fr;gap:16px}main section{min-width:0}#list .row{border-bottom:1px solid #e6eaed}#list button{border:0;padding:0;text-align:left;overflow-wrap:anywhere}#where{margin-top:15px;overflow-wrap:anywhere;font-weight:bold}#meta{margin:8px 0}.tools{display:flex;gap:6px;flex-wrap:wrap}details{margin-top:20px}#more{margin-top:10px}@media(max-width:750px){main{display:block}body{padding:7px}section{padding:14px}input{width:100%}}
</style>
<header><b>DiskLens &nbsp; / &nbsp; {{{E(s.Root.Name)}}}</b> &nbsp; · &nbsp; {{{s.At:dd.MM.yyyy HH:mm}}}
<h1>Свободно <b>{{{Fmt.Size(free)}}}</b> из {{{Fmt.Size(total)}}}</h1>
Занято {{{Fmt.Size(total-free)}}} &nbsp; · &nbsp; Файлов {{{s.Root.Count:N0}}} &nbsp; · &nbsp; Папок {{{s.Folders.Count-1:N0}}} &nbsp; · &nbsp; Закрыто {{{s.Root.Errors:N0}}}</header>
<section><h2>Папки и файлы</h2><div class="tools"><button id="home">К диску</button><button id="up">Выше</button><select id="type"><option>Папки</option><option>Файлы от 4 МиБ</option></select><input id="q" placeholder="Поиск по имени на всём диске"></div>
<div id="where">Открываю список…</div><small id="meta"></small><div id="list"></div><button id="more" hidden>Ещё 50</button></section>
<main><section><h2>Самые большие папки</h2>{{{summary}}}<p>Файлы в корне диска · {{{Fmt.Size(s.Root.Own)}}}</p>
<p>Размеры включают подпапки. Повторных жёстких ссылок пропущено {{{s.Duplicates:N0}}}, точек повторной обработки — {{{s.Root.Links:N0}}}. Расхождение с Windows может включать закрытые папки и служебные данные.</p>
<details><summary>Игровые папки и резервные копии · до 30 путей</summary><small>{{{examples}}}</small></details>
<details><summary>Недоступные папки · {{{s.Root.Errors}}}</summary><small>{{{unavailable}}}</small></details>
</section><section><h2>Что стоит проверить</h2><p>Здесь приведены полные размеры. Объём, который можно освободить, зависит от выбора файлов.</p>{{{tips}}}</section></main>
<small>Офлайн-отчёт. Содержит личные пути. Полное содержимое папок и очистка доступны в приложении DiskLens.</small>
<script id="data" type="application/octet-stream">{{{Convert.ToBase64String(buffer.ToArray())}}}</script>
<script>
(async()=>{
const el=id=>document.getElementById(id),put=(id,t)=>el(id).textContent=t;
try{
const b=atob(el('data').textContent),bytes=new Uint8Array(b.length);
for(let i=0;i<b.length;i++)bytes[i]=b.charCodeAt(i);
const [d,f]=await new Response(new Blob([bytes]).stream().pipeThrough(new DecompressionStream('gzip'))).json();
const size=n=>{let i=0;while(n>=1024&&i<4){i++;n/=1024}return n.toLocaleString('ru-RU',{maximumFractionDigits:2})+' '+['Б','КиБ','МиБ','ГиБ','ТиБ'][i]};
const path=i=>i===0?d[0][1]:path(d[i][0])+(d[i][0]?'\\':'')+d[i][1];
let folder=0,rows=[],end=0,files=false,query='';
function open(i){folder=i;el('q').value='';el('type').selectedIndex=0;refresh()}
function more(){
for(let j=end;j<Math.min(end+50,rows.length);j++){
const i=rows[j],x=(files?f:d)[i],r=document.createElement('div'),c=document.createElement('div'),btn=document.createElement('button'),v=document.createElement('strong');
r.className='row';btn.textContent=x[1];btn.onclick=()=>open(files?x[0]:i);c.append(btn);
const info=document.createElement('small');info.textContent=(files||query?path(x[0])+' ':'')+(files?'':x[4]+' файлов'+(x[5]?' · есть закрытые папки':''));c.append(info);
v.textContent=x[6]?'Нет доступа':size(x[2]);r.append(c,v);el('list').append(r);
}
end+=50;el('more').hidden=end>=rows.length
}
function refresh(){
files=el('type').selectedIndex===1;query=el('q').value.toLowerCase().trim();rows=[];end=0;
const arr=files?f:d;
for(let i=files?0:1;i<arr.length;i++){const a=arr[i];if(query?a[1].toLowerCase().includes(query):files||a[0]===folder)rows.push(i)}
rows.sort((a,b)=>arr[b][2]-arr[a][2]);el('list').replaceChildren();put('where',files||query?'Найдено на диске · '+rows.length:path(folder));
put('meta',files||query?'По размеру на диске':d[folder][6]?'Нет доступа':'Всего '+size(d[folder][2])+' · В самой папке '+size(d[folder][3])+' · Подпапок '+rows.length);more()
}
el('home').onclick=()=>open(0);el('up').onclick=()=>open(Math.max(0,d[folder][0]));el('more').onclick=more;el('type').onchange=refresh;
let timer;el('q').oninput=()=>{clearTimeout(timer);timer=setTimeout(refresh,200)};open(0);
}catch{put('where','Для просмотра дерева открой отчёт в современном браузере.')}
})();
</script></html>
""";
    }
}
