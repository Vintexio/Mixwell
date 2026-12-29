using System; using System.Collections.Generic; using System.IO; using System.Linq; using Newtonsoft.Json; using ModAtlas.Core.Models;
namespace ModAtlas.Services;
public sealed class WardrobeV3Service {
 public WardrobeV3State State {get;} public const int UndoCapacity=20; readonly string path; readonly Stack<string> undo=new();
 public WardrobeV3Service(string dataDirectory){Directory.CreateDirectory(dataDirectory); path=Path.Combine(dataDirectory,"wardrobe_v3.json"); State=Load();}
 WardrobeV3State Load(){foreach(var candidate in new[]{path,path+".bak",path+".bak2",path+".bak3"}){if(!File.Exists(candidate))continue;try{var state=JsonConvert.DeserializeObject<WardrobeV3State>(File.ReadAllText(candidate))??new(); state.FavoriteSlotPieces ??= new(); return state;}catch{}}return new();}
 static string Snapshot(Dictionary<string,List<string>>? value)=>JsonConvert.SerializeObject((value??new Dictionary<string,List<string>>()).OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).ToDictionary(x=>x.Key,x=>x.Value??new List<string>(),StringComparer.OrdinalIgnoreCase), Formatting.None);
 public IReadOnlyList<FavoriteSlotPiece> GetFavoritePiecesForSlot(string slotKey)=>State.FavoriteSlotPieces.Where(x=>string.Equals(x.SlotKey,slotKey,StringComparison.OrdinalIgnoreCase)).OrderByDescending(x=>x.Pinned).ThenByDescending(x=>x.CreatedAtUtc).ToList();
 public FavoriteSlotPiece AddOrUpdateFavoritePiece(string slotKey,string modDir,string displayName,Dictionary<string,List<string>>? optionSnapshot,string? coverImagePath=null)
 {
  var normalized=optionSnapshot?.ToDictionary(x=>x.Key,x=>x.Value?.ToList()??new List<string>(),StringComparer.OrdinalIgnoreCase)??new(StringComparer.OrdinalIgnoreCase);
  var serialized=Snapshot(normalized); FavoriteSlotPiece? result=null;
  Mutate(s=>{result=s.FavoriteSlotPieces.FirstOrDefault(x=>string.Equals(x.SlotKey,slotKey,StringComparison.OrdinalIgnoreCase)&&string.Equals(x.ModDir,modDir,StringComparison.OrdinalIgnoreCase)&&Snapshot(x.OptionSnapshot)==serialized); if(result==null){result=new FavoriteSlotPiece{SlotKey=slotKey,ModDir=modDir,DisplayName=displayName,OptionSnapshot=normalized,CoverImagePath=coverImagePath,CreatedAtUtc=DateTime.UtcNow};s.FavoriteSlotPieces.Add(result);} else {result.DisplayName=displayName; if(coverImagePath!=null)result.CoverImagePath=coverImagePath; result.OptionSnapshot=normalized;}}); return result!;
 }
 public bool RemoveFavoritePiece(string id){var x=State.FavoriteSlotPieces.FirstOrDefault(x=>x.Id==id);if(x==null)return false;Mutate(s=>s.FavoriteSlotPieces.Remove(x));return true;}
 public bool ToggleFavoritePiecePinned(string id){var x=State.FavoriteSlotPieces.FirstOrDefault(x=>x.Id==id);if(x==null)return false;Mutate(_=>x.Pinned=!x.Pinned);return true;}
 public bool UpdateFavoritePieceCover(string id,string coverImagePath){var x=State.FavoriteSlotPieces.FirstOrDefault(x=>x.Id==id);if(x==null)return false;Mutate(_=>x.CoverImagePath=coverImagePath);return true;}
 public void Save(){Rotate(); File.WriteAllText(path,JsonConvert.SerializeObject(State,Formatting.Indented));}
 void Rotate(){if(!File.Exists(path))return; if(File.Exists(path+".bak3"))File.Delete(path+".bak3"); if(File.Exists(path+".bak2"))File.Move(path+".bak2",path+".bak3"); if(File.Exists(path+".bak"))File.Move(path+".bak",path+".bak2"); File.Copy(path,path+".bak",true);}
 public void Mutate(Action<WardrobeV3State> action){undo.Push(JsonConvert.SerializeObject(State)); while(undo.Count>UndoCapacity){var a=undo.ToArray().Take(UndoCapacity).Reverse().ToArray();undo.Clear();foreach(var x in a)undo.Push(x);} action(State); Save();}
 public bool Undo(){if(undo.Count==0)return false; var restored=JsonConvert.DeserializeObject<WardrobeV3State>(undo.Pop())!; foreach(var p in typeof(WardrobeV3State).GetProperties()){p.SetValue(State,p.GetValue(restored));} Save(); return true;}
 public IEnumerable<string> GetNewPenumbraDirs(IEnumerable<string> dirs)=>dirs.Where(d=>!State.KnownPenumbraDirs.Contains(d)).ToList(); public void AcknowledgePenumbraDirs(IEnumerable<string> dirs){Mutate(s=>{foreach(var d in dirs)s.KnownPenumbraDirs.Add(d);});} public IEnumerable<string> DetectNew(IEnumerable<string> dirs){var fresh=GetNewPenumbraDirs(dirs).ToList(); AcknowledgePenumbraDirs(fresh); return fresh;}
 public WardrobeV3Category AddCategory(string name){WardrobeV3Category c=null!; Mutate(s=>{c=new WardrobeV3Category{Name=name};s.CustomCategories.Add(c);});return c;}
 public bool RenameCategory(string id,string name){var c=State.CustomCategories.FirstOrDefault(x=>x.Id==id);if(c==null)return false;Mutate(_=>c.Name=name);return true;}
 public bool MoveCategory(string id,int delta){var i=State.CustomCategories.FindIndex(x=>x.Id==id);var j=i+delta;if(i<0||j<0||j>=State.CustomCategories.Count)return false;Mutate(s=>{var x=s.CustomCategories[i];s.CustomCategories.RemoveAt(i);s.CustomCategories.Insert(j,x);});return true;}
 public bool DeleteCategory(string id)=>SetCategoryDeleted(id,true);
 public bool RestoreCategory(string id)=>SetCategoryDeleted(id,false);
 bool SetCategoryDeleted(string id,bool deleted){var c=State.CustomCategories.FirstOrDefault(x=>x.Id==id);if(c==null)return false;Mutate(_=>c.IsDeleted=deleted);return true;}
 public WardrobeV3Bundle MergeBundle(string name,IEnumerable<string> dirs,bool hideOriginal){WardrobeV3Bundle b=null!;Mutate(s=>{b=new WardrobeV3Bundle{Name=name,ModDirs=dirs.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),HideOriginalCards=hideOriginal};s.Bundles.Add(b);if(hideOriginal)foreach(var d in b.ModDirs)s.HiddenModDirs.Add(d);});return b;}
 public string ResolveSubcategory(string dir,string text){if(State.SubcategoryOverrides.TryGetValue(dir,out var x))return x;var c=State.CustomCategories.FirstOrDefault(c=>!c.IsDeleted&&c.Keywords.Any(k=>text.Contains(k,StringComparison.OrdinalIgnoreCase)));return c?.Name??string.Empty;}
 public void SetHidden(string dir,bool hidden)=>Mutate(s=>{if(hidden)s.HiddenModDirs.Add(dir);else s.HiddenModDirs.Remove(dir);});
 public void SetArchived(string modDir,bool archived)=>Mutate(s=>{if(string.IsNullOrWhiteSpace(modDir))return;if(archived){s.ArchivedModDirs.Add(modDir);s.WardrobeIncludedDirs.Add(modDir);}else s.ArchivedModDirs.Remove(modDir);});
 public bool IsArchived(string modDir)=>State.ArchivedModDirs.Contains(modDir);
 public void SetIncluded(string dir,bool included)=>Mutate(s=>{if(included)s.WardrobeIncludedDirs.Add(dir);else s.WardrobeIncludedDirs.Remove(dir);});
 public WardrobeV3Subcategory AddSubcategory(string parentCategoryId,string name){WardrobeV3Subcategory item=null!;Mutate(state=>{item=new WardrobeV3Subcategory{ParentCategoryId=parentCategoryId,Name=name};state.CustomSubcategories.Add(item);});return item;}
 public bool SetSubcategoryDeleted(string id,bool deleted){var item=State.CustomSubcategories.FirstOrDefault(x=>x.Id==id);if(item==null)return false;Mutate(_=>item.IsDeleted=deleted);return true;}
 public bool MoveCustomSortOrder(string dir,int targetIndex){var from=State.CustomSortOrder.FindIndex(x=>string.Equals(x,dir,StringComparison.OrdinalIgnoreCase));if(from<0||targetIndex<0||targetIndex>=State.CustomSortOrder.Count)return false;Mutate(state=>{var value=state.CustomSortOrder[from];state.CustomSortOrder.RemoveAt(from);state.CustomSortOrder.Insert(targetIndex,value);});return true;}
 public bool ReorderCustomSortOrder(string draggedDir,string targetDir,IReadOnlyList<string> visibleOrder){if(string.IsNullOrWhiteSpace(draggedDir)||string.IsNullOrWhiteSpace(targetDir)||string.Equals(draggedDir,targetDir,StringComparison.OrdinalIgnoreCase))return false;var merged=new List<string>(State.CustomSortOrder);foreach(var dir in visibleOrder){if(!string.IsNullOrWhiteSpace(dir)&&!merged.Any(x=>string.Equals(x,dir,StringComparison.OrdinalIgnoreCase)))merged.Add(dir);}if(!merged.Any(x=>string.Equals(x,draggedDir,StringComparison.OrdinalIgnoreCase)))merged.Add(draggedDir);if(!merged.Any(x=>string.Equals(x,targetDir,StringComparison.OrdinalIgnoreCase)))merged.Add(targetDir);var from=merged.FindIndex(x=>string.Equals(x,draggedDir,StringComparison.OrdinalIgnoreCase));var to=merged.FindIndex(x=>string.Equals(x,targetDir,StringComparison.OrdinalIgnoreCase));if(from<0||to<0||from==to)return false;var item=merged[from];merged.RemoveAt(from);merged.Insert(to,item);Mutate(state=>{state.CustomSortOrder.Clear();state.CustomSortOrder.AddRange(merged);});return true;}
 public void SetModInCustomCategory(string categoryId,string modDir,bool included)=>Mutate(s=>{var c=s.CustomCategories.FirstOrDefault(x=>x.Id==categoryId);if(c==null)return;if(included)c.ModDirs.Add(modDir);else c.ModDirs.Remove(modDir);});
 public void SetSubcategory(string dir,string category)=>Mutate(s=>s.SubcategoryOverrides[dir]=category);
 public void SetSlotVisibility(string dir,string slot,bool visible)=>Mutate(s=>{if(!s.SlotVisibilityOverrides.TryGetValue(dir,out var x))s.SlotVisibilityOverrides[dir]=x=new(); if(visible)x.Add(slot);else x.Remove(slot);});
}




