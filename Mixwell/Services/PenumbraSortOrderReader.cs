using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace ModAtlas.Services;
public sealed class PenumbraSortOrderReader
{
 public static IReadOnlyDictionary<string,string> Read(string path){try{return File.Exists(path)?Parse(File.ReadAllText(path)):Empty();}catch{return Empty();}}
 public static IReadOnlyDictionary<string,string> ReadFromConfigDirectory(string? dir){if(string.IsNullOrWhiteSpace(dir))return Empty();try{var x=Read(Path.Combine(dir,"mod_filesystem","organization.json"));if(x.Count>0)return x;x=Read(Path.Combine(dir,"sort_order.json"));return x.Count>0?x:Read(Path.Combine(dir,"sort_order.json.bak"));}catch{return Empty();}}
 public static IReadOnlyDictionary<string,string> Parse(string json){try{var root=JToken.Parse(json);if(root is JObject o&&o.TryGetValue("Data",StringComparison.OrdinalIgnoreCase,out var data))root=data;var r=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);Walk(root,string.Empty,r);return r;}catch{return Empty();}}
 static void Walk(JToken token,string inherited,IDictionary<string,string> result){if(token is not JObject obj)return;foreach(var p in obj.Properties()){if(p.Name.Equals("Data",StringComparison.OrdinalIgnoreCase)){Walk(p.Value,inherited,result);continue;}var v=p.Value;if(v.Type==JTokenType.String){var path=Normalize(v.Value<string>());if(path.Length>0)result[p.Name]=path;continue;}if(v is JObject child){var direct=child["Folder"]?.Value<string>()??child["Path"]?.Value<string>()??child["VirtualPath"]?.Value<string>();var folder=Normalize(direct);if(folder.Length==0)folder=inherited;if(folder.Length>0&&(child["Mod"]!=null||direct!=null))result[p.Name]=folder;if(child["Mods"] is JObject mods)Walk(mods,Join(inherited,folder),result);else if(child["Data"] is JObject nested)Walk(nested,Join(inherited,folder),result);else if(child["Children"] is JObject children)Walk(children,Join(inherited,folder),result);else if(direct==null)Walk(child,inherited,result);}}}
 static string Join(string a,string b)=>string.IsNullOrEmpty(a)?b:string.IsNullOrEmpty(b)?a:a+"/"+b;
 static string Normalize(string? value)=>string.Join("/",(value??string.Empty).Replace('\\','/').Split('/',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries));
 static IReadOnlyDictionary<string,string> Empty()=>new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
 public static IEnumerable<string> Filter(IEnumerable<string> dirs,IReadOnlyDictionary<string,string> folders,string prefix){prefix=Normalize(prefix).TrimEnd('/');return dirs.Where(d=>folders.TryGetValue(d,out var f)&&(prefix.Length==0||f.Equals(prefix,StringComparison.OrdinalIgnoreCase)||f.StartsWith(prefix+"/",StringComparison.OrdinalIgnoreCase)));}
}
