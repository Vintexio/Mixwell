using System.Collections.Generic;
using System; using System.Linq; using System.Numerics; using Dalamud.Interface.Windowing; using Dalamud.Bindings.ImGui; using ModAtlas.Core.Models; using ModAtlas.Services;
namespace ModAtlas.UI;
public sealed class MinimalWardrobeWindow : Window {
 bool collectMode; bool wearableOnly; string category="??"; readonly HashSet<string> selected=new(StringComparer.OrdinalIgnoreCase);
 readonly Configuration config; readonly ModIndexService index; readonly WardrobeSlotService wardrobe; readonly Action save; string search=""; int sort;
 public MinimalWardrobeWindow(Configuration config,ModIndexService index,WardrobeSlotService wardrobe,Action save):base("Mixwell##MinimalWardrobe"){this.config=config;this.index=index;this.wardrobe=wardrobe;this.save=save;SizeConstraints=new WindowSizeConstraints{MinimumSize=new Vector2(700,480),MaximumSize=new Vector2(1400,1000)};}
 public override void Draw(){ImGui.Text("Mixwell"); ImGui.InputText("??",ref search,128); ImGui.Checkbox("??",ref collectMode); var entries=index.GetAllEntriesSnapshot().Where(m=>string.IsNullOrWhiteSpace(search)||m.DisplayName.Contains(search,StringComparison.OrdinalIgnoreCase)).Where(m=>!wearableOnly||ModIndexService.IsGlamourerWearable(m)).ToList(); ImGuiListClipper c=new(); c.Begin((entries.Count+2)/3); while(c.Step()){for(int r=(int)c.DisplayStart;r<c.DisplayEnd;r++){for(int col=0;col<3;col++){int i=r*3+col;if(i>=entries.Count)continue;var e=entries[i];ImGui.BeginGroup();ImGui.TextWrapped(e.DisplayName);ImGui.TextDisabled(e.DiscoveredEmbeddedImages.Count>0?"??":"??");if(ImGui.SmallButton("??##"+e.DirectoryName))wardrobe.ApplyModInScope(e,WardrobeApplyScope.OutfitSet,null,out _,out _);ImGui.EndGroup();ImGui.SameLine();}ImGui.NewLine();}}c.End(); if(wardrobe.HasTemporaryOutfit&&ImGui.Button("??"))wardrobe.RestoreBeforeWardrobe(out _); }
}


