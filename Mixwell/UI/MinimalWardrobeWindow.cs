using System.Collections.Generic;
using System; using System.Linq; using System.Numerics; using Dalamud.Interface.Windowing; using Dalamud.Bindings.ImGui; using ModAtlas.Core.Models; using ModAtlas.Services;
namespace ModAtlas.UI;
public sealed class MinimalWardrobeWindow : Window {
 bool collectMode; DateTime undoNoticeUntil; string undoNotice=""; bool showImport; bool showParts; bool wearableOnly; string category="??"; readonly HashSet<string> selected=new(StringComparer.OrdinalIgnoreCase);
 readonly Configuration config; readonly ModIndexService index; readonly WardrobeSlotService wardrobe; readonly WardrobeV3Service v3; readonly Action save; string search=""; int sort;
 public MinimalWardrobeWindow(Configuration config,ModIndexService index,WardrobeSlotService wardrobe,Action save, WardrobeV3Service? v3 = null):base("Mixwell##MinimalWardrobe"){this.config=config;this.index=index;this.wardrobe=wardrobe;this.v3=v3??new WardrobeV3Service(System.IO.Path.GetTempPath());this.save=save;SizeConstraints=new WindowSizeConstraints{MinimumSize=new Vector2(700,480),MaximumSize=new Vector2(1400,1000)};}
 public override void Draw(){
  if(ImGui.IsKeyDown(ImGuiKey.ModCtrl)&&ImGui.IsKeyPressed(ImGuiKey.Z)){if(v3.Undo()){undoNotice="已撤回";undoNoticeUntil=DateTime.UtcNow.AddSeconds(5);}else{undoNotice="没有可撤回操作";undoNoticeUntil=DateTime.UtcNow.AddSeconds(5);}}
  if(ImGui.BeginPopupModal("undo",ref showImport,ImGuiWindowFlags.AlwaysAutoResize)){ImGui.Text("???????????");ImGui.EndPopup();}
  ImGui.Text("Mixwell"); if(DateTime.UtcNow<undoNoticeUntil){ImGui.SameLine();ImGui.TextColored(new Vector4(0.33f,0.80f,0.91f,1),undoNotice);} if(ImGui.Button("? Penumbra ??"))showImport=true; ImGui.SameLine(); ImGui.InputText("??",ref search,128); ImGui.SameLine(); ImGui.Checkbox("????",ref wearableOnly); ImGui.Checkbox("??",ref collectMode);
  if(showImport){ImGui.BeginChild("import",new Vector2(420,180),true);ImGui.Text("Penumbra Mod ??");var available=index.GetAllEntriesSnapshot().Where(x=>!config.NewImportedMods.Contains(x.DirectoryName)&&(!wearableOnly||ModIndexService.IsGlamourerWearable(x))).Where(x=>string.IsNullOrWhiteSpace(search)||x.DisplayName.Contains(search,StringComparison.OrdinalIgnoreCase));foreach(var e in available.Take(80)){bool pick=selected.Contains(e.DirectoryName);if(ImGui.Selectable(e.DisplayName,pick)){if(!selected.Add(e.DirectoryName))selected.Remove(e.DirectoryName);}}if(ImGui.Button("????")){foreach(var d in selected){config.NewImportedMods.Add(d);}save();selected.Clear();showImport=false;}ImGui.SameLine();if(ImGui.Button("??"))showImport=false;ImGui.EndChild();}
ImGui.Text("Mixwell"); if(DateTime.UtcNow<undoNoticeUntil){ImGui.SameLine();ImGui.TextColored(new Vector4(0.33f,0.80f,0.91f,1),undoNotice);} ImGui.InputText("??",ref search,128); ImGui.Checkbox("??",ref collectMode); var entries=index.GetAllEntriesSnapshot().Where(m=>string.IsNullOrWhiteSpace(search)||m.DisplayName.Contains(search,StringComparison.OrdinalIgnoreCase)).Where(m=>!wearableOnly||ModIndexService.IsGlamourerWearable(m)).ToList(); ImGuiListClipper c=new(); c.Begin((entries.Count+2)/3); while(c.Step()){for(int r=(int)c.DisplayStart;r<c.DisplayEnd;r++){for(int col=0;col<3;col++){int i=r*3+col;if(i>=entries.Count)continue;var e=entries[i];ImGui.BeginGroup();ImGui.TextWrapped(e.DisplayName);ImGui.TextDisabled(e.DiscoveredEmbeddedImages.Count>0?"??":"??");if(ImGui.SmallButton("??##"+e.DirectoryName))wardrobe.ApplyModInScope(e,WardrobeApplyScope.OutfitSet,null,out _,out _);ImGui.EndGroup();ImGui.SameLine();}ImGui.NewLine();}}c.End(); if(wardrobe.HasTemporaryOutfit&&ImGui.Button("??"))wardrobe.RestoreBeforeWardrobe(out _); }
}






