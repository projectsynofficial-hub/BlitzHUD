using System.Numerics;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace KingdomHeartsPlugin.UIElements.Command;

// From KH Command UI (Ria), re-themed for Blitz HUD. Native-only art. The original action components and their event handlers are never replaced.
internal unsafe sealed class NativeCommandMenu : IDisposable
{
    private readonly IGameGui gui;
    private readonly IAddonLifecycle lifecycle;
    private readonly ITextureProvider textures;
    private readonly CommandUiSettings cfg;
    private readonly string directory;
    private readonly string[] names = ["_ActionBar", "_ActionBar01", "_ActionBar02", "_ActionBar03"];
    private readonly Dictionary<int, Entry> entries = new();
    private readonly Dictionary<string, Task<IDalamudTextureWrap>> pending = new();
    private readonly CancellationTokenSource cts = new();
    private bool disposed, failed;
    private string error = "";
    private int pulseSelected = -1;
    private readonly int[] previousPulse = new int[4];
    public string Status { get; private set; } = "Waiting for native hotbars.";
    public bool IsAttached => entries.Count > 0;
    public bool NeedsPosition { get; set; } = true;
    private sealed class Entry
    {
        public nint Unit, Root, Node;
        public short OriginalX, OriginalY;
        public bool Moved;
        public string Key = "";
        public Bounds Box;
        public float Scale;
    }
    private readonly record struct Bounds(float X,float Y,float W,float H);
    public NativeCommandMenu(IGameGui gui, IAddonLifecycle lifecycle, ITextureProvider textures, CommandUiSettings cfg, string directory)
    {
        this.gui=gui; this.lifecycle=lifecycle; this.textures=textures; this.cfg=cfg; this.directory=directory;
        lifecycle.RegisterListener(AddonEvent.PreFinalize,names,BeforeFinalize);
    }
    private void BeforeFinalize(AddonEvent type, AddonArgs args)
    {
        int number=Array.IndexOf(names,args.AddonName);
        if(number<0) return;
        if(entries.TryGetValue(number,out var e) && e.Unit==args.Addon.Address)
        {
            Remove(number,false);
            NeedsPosition=true;
        }
    }
    private static T* Alloc<T>() where T:unmanaged
    {
        var p=IMemorySpace.GetUISpace()->Malloc<T>();
        if(p==null) throw new OutOfMemoryException(typeof(T).Name);
        *p=default;
        return p;
    }
    private static bool LocalBounds(AtkResNode* node, AtkResNode* root, out Bounds box)
    {
        box=default;
        if(node==null || root==null || node->Width<1 || node->Height<1) return false;
        float x=0,y=0,w=node->Width,h=node->Height;
        for(int depth=0;depth<32 && node!=null;depth++,node=node->ParentNode)
        {
            if(node==root) { box=new(x,y,w,h); return float.IsFinite(x+y+w+h)&&w>0&&h>0; }
            if(!float.IsFinite(node->ScaleX+node->ScaleY+node->X+node->Y) || node->ScaleX<=0 || node->ScaleY<=0 || Math.Abs(node->Rotation)>.01f) return false;
            x=(x-node->OriginX)*node->ScaleX+node->OriginX+node->X;
            y=(y-node->OriginY)*node->ScaleY+node->OriginY+node->Y;
            w*=node->ScaleX; h*=node->ScaleY;
        }
        return false;
    }
    private static bool Measure(AddonActionBarX* bar, AtkUnitBase* unit, int cols, out Bounds box, out string source)
    {
        box=default;source="no usable container";
        var root=unit->RootNode;
        if(root==null) return false;
        // Native local-space geometry, not ScreenX/ScreenY. Read the real drop components when available.
        var baseBar=(AddonActionBarBase*)bar;
        if(baseBar->ActionBarSlotVector.Count>=12 && baseBar->ActionBarSlotVector.Count<=48)
        {
            var bounds=new List<Bounds>(12);
            for(int i=0;i<12;i++)
            {
                var slot=baseBar->ActionBarSlotVector[i];
                if(slot.ComponentDragDrop!=null && LocalBounds((AtkResNode*)slot.ComponentDragDrop->OwnerNode,root,out var b)) bounds.Add(b);
            }
            if(bounds.Count==12)
            {
                float l=bounds.Min(b=>b.X),t=bounds.Min(b=>b.Y),r=bounds.Max(b=>b.X+b.W),bot=bounds.Max(b=>b.Y+b.H);
                float w=r-l,h=bot-t;
                if(Reasonable(w,h,cols)) { box=new(l,t,w,h);source="native drop components";return true; }
            }
        }
        // The hotbar's native ContainerNode is a stable local-space anchor. Do not use an estimated
        // screen origin, do not require visible icons, and never synthesize interactive slots.
        if(LocalBounds(bar->ContainerNode,root,out var c) && Reasonable(c.W,c.H,cols))
        { box=c;source="native container";return true; }
        // Some client versions use a root-sized container. The root is the native hotbar's actual extent.
        if(Reasonable(root->Width,root->Height,cols))
        { box=new(0,0,root->Width,root->Height);source="native root bounds";return true; }
        source=$"unsupported geometry: root {root->Width}x{root->Height}, slots {baseBar->ActionBarSlotVector.Count}";
        return false;
    }
    private static bool Reasonable(float w,float h,int cols)
    {
        int rows=12/cols;
        return float.IsFinite(w+h)&&w>=cols*12&&h>=rows*12&&w<=cols*160&&h<=rows*160&&w/h>cols/(float)rows*.45f&&w/h<cols/(float)rows*2.2f;
    }
    private IDalamudTextureWrap? GetTexture(string key)
    {
        if(!pending.TryGetValue(key,out var task))
        {
            pending[key]=textures.GetFromFile(Path.Combine(directory,"Textures","Command",key+".png")).RentAsync(cts.Token);
            return null;
        }
        if(task.IsFaulted) throw task.Exception!.GetBaseException();
        return task.IsCompletedSuccessfully ? task.Result : null;
    }
    // Add as earliest sibling. The game's child pointer references the last child;
    // rendering proceeds from earliest to latest. No collision, events or input flags.
    private static bool InsertBehind(AtkUnitBase* unit, AtkResNode* root, AtkResNode* node)
    {
        if(root==null||root->ChildNode==null||root->ChildCount==ushort.MaxValue) return false;
        var first=root->ChildNode;
        for(int i=0;first->PrevSiblingNode!=null;i++) { if(i>1024) return false; first=first->PrevSiblingNode; }
        if(first->ParentNode!=root) return false;
        node->ParentNode=root;
        node->NextSiblingNode=first;
        node->PrevSiblingNode=null;
        first->PrevSiblingNode=node;
        root->ChildCount++;
        unit->UldManager.UpdateDrawNodeList();
        return true;
    }
    private static bool IsChild(AtkResNode* root, AtkResNode* target)
    {
        if(root==null||target==null) return false;
        var p=root->ChildNode;
        for(int i=0;p!=null&&i<1024;i++,p=p->PrevSiblingNode) if(p==target) return true;
        return false;
    }
    private static void FreeImage(AtkImageNode* image)
    {
        if(image==null) return;
        var list=image->PartsList;
        image->PartsList=null;
        if(list!=null)
        {
            var part=list->Parts;
            if(part!=null)
            {
                if(part->UldAsset!=null)
                {
                    if(part->UldAsset->AtkTexture.TextureType==TextureType.KernelTexture && part->UldAsset->AtkTexture.KernelTexture!=null)
                        part->UldAsset->AtkTexture.KernelTexture->DecRef();
                    part->UldAsset->AtkTexture.KernelTexture=null;
                    part->UldAsset->AtkTexture.TextureType=0;
                    IMemorySpace.Free(part->UldAsset);
                }
                IMemorySpace.Free(part);
            }
            IMemorySpace.Free(list);
        }
        ((AtkResNode*)image)->Destroy(true);
    }
    private AtkImageNode* NewImage(IDalamudTextureWrap wrap, int number)
    {
        var image=AtkUldManager.CreateAtkImageNode();
        if(image==null) throw new InvalidOperationException("Native image node creation failed.");
        try
        {
            var node=(AtkResNode*)image;
            node->NodeId=0x4B480100u+(uint)number;
            node->Type=NodeType.Image;
            node->NodeFlags=NodeFlags.Visible|NodeFlags.AnchorTop|NodeFlags.AnchorLeft;
            node->Priority=0;
            node->SetScale(1,1);node->SetAlpha(255);
            node->MultiplyRed=node->MultiplyGreen=node->MultiplyBlue=100;
            image->PartId=0;image->WrapMode=2;image->Flags=ImageNodeFlags.AutoFit;
            image->PartsList=Alloc<AtkUldPartsList>();
            var list=image->PartsList;
            list->Parts=Alloc<AtkUldPart>();list->PartCount=1;
            list->Parts->UldAsset=Alloc<AtkUldAsset>();
            list->Parts->Width=(ushort)wrap.Width;list->Parts->Height=(ushort)wrap.Height;
            var a=list->Parts->UldAsset;
            a->AtkTexture.Ctor();
            var kernel=(Texture*)textures.ConvertToKernelTexture(wrap,true);
            if(kernel==null) throw new InvalidOperationException("Could not convert tray artwork to a native texture.");
            a->AtkTexture.KernelTexture=kernel;a->AtkTexture.TextureType=TextureType.KernelTexture;
            return image;
        }
        catch { FreeImage(image);throw; }
    }
    private static void SetImageBounds(AtkResNode* node,Bounds b,int cols)
    {
        // Texture's slot region is at logical (88,44), with the rest outside the actual slots.
        float sx=b.W/(cols*40f), sy=b.H/(12/cols*40f);
        float w=(cols*40+164)*sx,h=(12/cols*40+58)*sy;
        node->SetPositionFloat(b.X-88*sx,b.Y-44*sy);
        node->SetWidth((ushort)Math.Clamp(MathF.Round(w),1,4096));
        node->SetHeight((ushort)Math.Clamp(MathF.Round(h),1,4096));
        node->IsDirty=true;
    }
    private void Remove(int number,bool restore)
    {
        if(!entries.Remove(number,out var e))return;
        var addon=gui.GetAddonByName(names[number]);
        if(addon.IsNull||addon.Address!=e.Unit) return; // game owns destroyed tree; never dereference stale pointers
        var unit=(AtkUnitBase*)addon.Address;
        var root=unit->RootNode;
        var node=(AtkResNode*)e.Node;
        if((nint)root==e.Root&&IsChild(root,node))
        {
            var prev=node->PrevSiblingNode;var next=node->NextSiblingNode;
            if(prev!=null)prev->NextSiblingNode=next;
            if(next!=null)next->PrevSiblingNode=prev;
            if(root->ChildNode==node)root->ChildNode=prev;
            if(root->ChildCount>0)root->ChildCount--;
            node->ParentNode=node->PrevSiblingNode=node->NextSiblingNode=null;
            unit->UldManager.UpdateDrawNodeList();
            FreeImage((AtkImageNode*)node);
        }
        if(restore&&e.Moved)unit->SetPosition(e.OriginalX,e.OriginalY);
    }
    private void ReplaceImage(Entry e,AtkUnitBase* unit,IDalamudTextureWrap wrap,int number,string key,Bounds box,int cols)
    {
        // Retain original unit position snapshot when replacing selection art.
        if(e.Node!=0)
        {
            var root=unit->RootNode;var node=(AtkResNode*)e.Node;
            if(IsChild(root,node))
            {
                var prev=node->PrevSiblingNode;var next=node->NextSiblingNode;
                if(prev!=null)prev->NextSiblingNode=next;if(next!=null)next->PrevSiblingNode=prev;
                if(root->ChildNode==node)root->ChildNode=prev;
                if(root->ChildCount>0)root->ChildCount--;
                node->ParentNode=node->PrevSiblingNode=node->NextSiblingNode=null;
                unit->UldManager.UpdateDrawNodeList();FreeImage((AtkImageNode*)node);
            }
            e.Node=0;
        }
        var image=NewImage(wrap,number);
        SetImageBounds((AtkResNode*)image,box,cols);
        if(!InsertBehind(unit,unit->RootNode,(AtkResNode*)image)) { FreeImage(image);throw new InvalidOperationException("Native root child chain unavailable."); }
        e.Node=(nint)image;e.Key=key;e.Box=box;
    }
    public void Update(bool enabled,Vector2 screen)
    {
        if(disposed)return;
        if(!enabled||failed)
        {
            foreach(var n in entries.Keys.ToArray())Remove(n,true);
            Status=failed?"Native menu paused: "+error:"Native command menu disabled.";NeedsPosition=true;return;
        }
        try
        {
            var status=new List<string>(4);
            for(int n=0;n<4;n++)
            {
                var addon=gui.GetAddonByName(names[n]);
                if(addon.IsNull||!addon.IsReady||!addon.IsVisible){ status.Add($"HB {n+1}: waiting for visible bar");continue; }
                var unit=(AtkUnitBase*)addon.Address;var bar=(AddonActionBarX*)unit;
                int cols=bar->ActionBarLayout==ActionBarLayout.Layout6X2?6:bar->ActionBarLayout==ActionBarLayout.Layout4X3?4:0;
                if(cols==0){Remove(n,true);status.Add($"HB {n+1}: native shape {bar->ActionBarLayout} (6x2 / 4x3 supported)");continue;}
                if(unit->RootNode==null){status.Add($"HB {n+1}: waiting for root");continue;}
                if(!Measure(bar,unit,cols,out var b,out var source)){status.Add($"HB {n+1}: "+source);continue;}
                int pulse=((AddonActionBarBase*)unit)->CurrentPulsingSlots;
                if(pulse!=0&&pulse!=previousPulse[n])pulseSelected=n;
                previousPulse[n]=pulse;
                bool selected=n==(cfg.FollowHotbarPulse&&pulseSelected>=0?pulseSelected:cfg.SelectedRow);
                string key=$"native_{cols}_{n+1}_{(selected?1:0)}_{(cfg.ShowSelector?1:0)}";
                var wrap=GetTexture(key);
                if(wrap==null){status.Add($"HB {n+1}: loading Blitz tray art");continue;}
                if(entries.TryGetValue(n,out var e)&&e.Unit!=addon.Address) {entries.Remove(n);e=null;NeedsPosition=true;}
                if(e!=null&&e.Root!=(nint)unit->RootNode){e.Root=(nint)unit->RootNode;e.Node=0;NeedsPosition=true;}
                if(e==null)
                {
                    e=new Entry{Unit=addon.Address,Root=(nint)unit->RootNode,OriginalX=unit->X,OriginalY=unit->Y,Scale=addon.Scale,Box=b};
                    entries[n]=e;NeedsPosition=true;
                }
                if(e.Box!=b)NeedsPosition=true;
                if(e.Node==0||e.Key!=key||!IsChild(unit->RootNode,(AtkResNode*)e.Node))ReplaceImage(e,unit,wrap,n,key,b,cols);
                if(e.Box!=b){SetImageBounds((AtkResNode*)e.Node,b,cols);e.Box=b;NeedsPosition=true;}
                if(Math.Abs(e.Scale-addon.Scale)>.001f){e.Scale=addon.Scale;NeedsPosition=true;}
                status.Add($"HB {n+1}: native Blitz tray / {cols}x{12/cols} / {source}");
            }
            Status=string.Join("\n",status);
            // Position once, or when a real node/layout changes; never move a drag target during a drop.
            if(NeedsPosition&&entries.Count>0&&screen.X>100&&screen.Y>100)Stack(screen);
        }
        catch(Exception ex){failed=true;error=ex.Message;Status="Native menu paused: "+error;foreach(var n in entries.Keys.ToArray())Remove(n,true);}
    }
    private void Stack(Vector2 screen)
    {
        var active=new List<(int Number,Entry Entry)>();
        foreach(var pair in entries.OrderBy(p=>p.Key))
        {
            var addon=gui.GetAddonByName(names[pair.Key]);
            if(addon.IsNull||!addon.IsReady||!addon.IsVisible||addon.Address!=pair.Value.Unit)continue;
            if(((AddonActionBarBase*)addon.Address)->DragDropInProgress)return;
            active.Add((pair.Key,pair.Value));
        }
        if(active.Count==0)return;
        float gap=Math.Clamp(cfg.BarGap,0,30);
        float maxWidth=active.Max(p=>p.Entry.Box.W*p.Entry.Scale+164*p.Entry.Scale);
        float height=active.Sum(p=>p.Entry.Box.H*p.Entry.Scale+12*p.Entry.Scale)+gap*(active.Count-1);
        float x=Math.Clamp(cfg.X,82,Math.Max(82,screen.X-maxWidth));
        float y=Math.Clamp(cfg.Y,48,Math.Max(48,screen.Y-height-12));
        cfg.X=x;cfg.Y=y;
        foreach(var (number,e) in active)
        {
            var unit=(AtkUnitBase*)e.Unit;
            // Local bounds + native addon origin, not frame-by-frame projected screen slot rectangles.
            float scale=e.Scale;
            float nx=x-e.Box.X*scale,ny=y-e.Box.Y*scale;
            unit->SetPosition((short)Math.Clamp(MathF.Round(nx),short.MinValue,short.MaxValue),(short)Math.Clamp(MathF.Round(ny),short.MinValue,short.MaxValue));
            e.Moved=true;
            y+=(e.Box.H+12)*scale+gap;
        }
        NeedsPosition=false;
    }
    public void Retry(){failed=false;error="";NeedsPosition=true;foreach(var key in pending.Where(p=>p.Value.IsFaulted||p.Value.IsCanceled).Select(p=>p.Key).ToArray())pending.Remove(key);}
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        lifecycle.UnregisterListener(BeforeFinalize);
        foreach(var n in entries.Keys.ToArray())Remove(n,true);
        cts.Cancel();
        foreach(var task in pending.Values)
            if(task.IsCompletedSuccessfully)task.Result.Dispose();
            else _=task.ContinueWith(t=>{if(t.IsCompletedSuccessfully)t.Result.Dispose();else _=t.Exception;},TaskScheduler.Default);
        pending.Clear();cts.Dispose();
    }
}
