using System;using System.Collections.Generic;using System.IO;using System.Linq;using Newtonsoft.Json.Linq;
namespace ModAtlas.Services;
public sealed class PenumbraSortOrderReader {
 public static IReadOnlyDictionary<string,string> Read(string path){try{if(!File.Exists(path))return new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);return Parse(File.ReadAllText(path));}catch{return new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);}}
 public static IReadOnlyDictionary<string,string> Parse(string json){try{var o=JToken.Parse(json);var r=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);if(o is JObject obj){foreach(var p in obj.Properties()){var v=p.Value.Type==JTokenType.String?p.Value.Value<string>():p.Value["Folder"]?.Value<string>();if(!string.IsNullOrWhiteSpace(v))r[p.Name]=v;}}return r;}catch{return new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);}}
 public static IEnumerable<string> Filter(IEnumerable<string> dirs,IReadOnlyDictionary<string,string> folders,string folder)=>dirs.Where(d=>folders.TryGetValue(d,out var f)&&string.Equals(f,folder,StringComparison.OrdinalIgnoreCase));
}
