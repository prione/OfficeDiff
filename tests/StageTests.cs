using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OfficeDiff
{
    static partial class Tests
    {
        static Package.FlowNode[] LayoutNodes(string layoutId,string definition=null,bool cache=false)
        {
            string book=DiagramBook(Model.Replace("'tree'","'"+layoutId+"'"),cache,false,definition);
            using (var doc=Package.Direct(book,None))
                return doc.Tiles[1].Drawings.Select(d=>d.Shape).Where(n=>n!=null && n.Diagram!=null).OrderBy(n=>n.Id).ToArray();
        }

        static List<Difference> LayoutChanges(string one,string two,bool cache=false)
        {
            using (var s=new RenderSession())
            {
                s.Start(new[]{DiagramBook(one,cache),DiagramBook(two,cache)},None).GetAwaiter().GetResult();
                var found=s.ScanEntries(2,true,None).GetAwaiter().GetResult();
                Check((found.Count!=0)==(FindSheet(s,0)==2),"model and search agree");
                return found;
            }
        }

        static void TestLayouts()
        {
            var items=LayoutNodes("orgChart1");
            Check(items.Length==3 && items[2].Bounds.Top>items[0].Bounds.Bottom &&
                items[2].SmartParent==items[0],"hierarchy puts the child below its own parent");
            items=LayoutNodes("horizontalList");
            Check(items[0].Bounds.Right<items[1].Bounds.Left,"horizontal list");
            items=LayoutNodes("VerticalList");
            Check(items[0].Bounds.Bottom<items[1].Bounds.Top,"vertical list");
            items=LayoutNodes("basicProcess");
            Check(items.All(x=>x.Kind=="chevron"),"process uses arrow shapes");
            items=LayoutNodes("basicCycle");
            Check(items.All(x=>x.Kind=="ellipse") && items[0].Bounds.Top<items[1].Bounds.Top &&
                items[1].Bounds.Left!=items[2].Bounds.Left,"cycle shape positions");
            items=LayoutNodes("basicPyramid");
            Check(items[0].Kind=="pyramidBand" && items[0].W<items[1].W && items[1].W<items[2].W,"pyramid steps");
            items=LayoutNodes("basicMatrix");
            Check(items[0].Bounds.Top==items[1].Bounds.Top && items[2].Bounds.Top>items[0].Bounds.Top,"matrix rows");
            items=LayoutNodes("venn1");
            Check(items[0].Bounds.IntersectsWith(items[1].Bounds) && items[1].Fill.A<255,"translucent Venn circles");
            Check(items[0].DisplayLabel.Bottom<items[0].H/2 && items[0].TextBox.IsEmpty,
                "Venn label stays outside the intersection without changing document geometry");
            const string definition="<layoutDef><layoutNode><alg type='lin'><param type='linDir' val='fromB'/></alg>"+
                "<layoutNode><shape type='diamond'/></layoutNode><constrLst><constr type='sp' fact='0.25'/></constrLst>"+
                "</layoutNode></layoutDef>";
            items=LayoutNodes("cycle",definition);
            Check(items[0].Kind=="diamond" && items[0].Bounds.Top>items[1].Bounds.Top && items[0].W==300,
                "definition direction, shape and spacing override the preset");
            items=LayoutNodes("cycle",definition,true);
            Check(items.All(x=>!x.Generated && x.Kind=="ellipse") && items[0].Bounds.Top==items[1].Bounds.Top,
                "saved drawing takes precedence");
            string model=Model.Replace("tree","horizontalList");
            string add=model.Replace("<pt modelId='a'>","<pt modelId='extra'><t><p><r><t>開始</t></r></p></t></pt><pt modelId='a'>")
                .Replace("destId='b' srcOrd='1'","destId='b' srcOrd='2'")
                .Replace("destId='a'/>","destId='extra'/><cxn srcId='root' destId='a' srcOrd='1'/>");
            Check(LayoutChanges(model.Replace("horizontalList","venn1"),add.Replace("horizontalList","venn1")).Count==1,
                "Venn label reflow is display only");
            var inserted=LayoutChanges(model,add);
            Check(inserted.Count==1 && inserted[0].Matches("追加") && inserted[0].Matches("開始"),"insertion suppresses reflow, not the new node");
            Check(LayoutChanges(add,model).Single().Matches("削除"),"deletion suppresses reflow");
            var moved=LayoutChanges(model,model.Replace("destId='a'/>","destId='a' srcOrd='2'/>"));
            Check(moved.Count==2 && moved.All(x=>x.Matches("順序")),"real order inversion, no automatic move noise");
            Check(LayoutChanges(model,model.Replace("horizontalList","basicProcess")).Single().Matches("レイアウト"),"one layout edit for the diagram");
            Check(LayoutChanges(model,model.Replace("<pt modelId='a'>","<pt modelId='a'><spPr><solidFill><srgbClr val='DD4400'/></solidFill></spPr>"))
                .Single().Matches("塗りつぶし"),"explicit model fill");
            Check(LayoutChanges(model,model.Replace("<pt modelId='a'>","<pt modelId='a'><spPr><prstGeom prst='ellipse'/></spPr>"))
                .Single().Matches("形状"),"explicit model geometry");
            Check(LayoutChanges(model,model.Replace("</cxnLst>","<cxn type='rel' srcId='b' destId='c'/></cxnLst>"))
                .Single().Matches("接続"),"additional SmartArt relation");
            string shifted=model.Replace("<pt modelId='a'>","<pt modelId='a'><prSet custLinFactX='100'/>");
            Check(LayoutChanges(model,shifted).Count==0 && LayoutChanges(model,shifted.Replace("'100'","'5000'")).Single().Matches("位置"),
                "tiny adjustment ignored, manual move detected");
        }

        static void TestStaging()
        {
            string art=String.Concat(Enumerable.Range(0,36).Select(i=>At(10,640+i*60,120,30,
                NodeA.Replace("id='2'","id='"+(10+i)+"'").Replace("name='A'","name='B"+i+"'"))));
            art+=new string(' ',205000)+At(20,20,100,40,NodeA);
            string modified=art.Substring(0,art.LastIndexOf("申請",StringComparison.Ordinal))+"承認"+
                art.Substring(art.LastIndexOf("申請",StringComparison.Ordinal)+2);
            using (var s=new RenderSession())
            {
                s.Open(new[]{FlowBook(art),FlowBook(modified)},None,true).GetAwaiter().GetResult();
                Check(s.PendingRows && s.PreviewArt,"large drawing stages its anchor scan");
                using (var pair=s.Read(1,true,None).GetAwaiter().GetResult()) Check(!pair.Changed,"preview has no late anchors");
                s.FinishRows(None).GetAwaiter().GetResult();
                Check(!s.PendingRows && FindSheet(s,0)==1 && s.ScanEntries(1,true,None).Result.Single().Matches("承認"),
                    "late overlapping shape included in final first range");
                Check(s.Prefetch(1,true,None).Result,"neighbor prefetch");
                using (var pair=s.Display(2,true,None).Result) Check(!pair.Changed && pair.Left.Page!=null,"prefetch yields visible page");
            }
            using (var store=new DifferenceStore())
            {
                for (int i=1;i<=32;i++) store.Add(i,Group(i,384));
                var failed=false;
                try { store.FilterAsync("予算",new CancellationToken(true)).GetAwaiter().GetResult(); }
                catch(OperationCanceledException) { failed=true; }
                Check(failed && store.Count==store.Total,"cancelled filter leaves the list intact");
                store.FilterAsync("実績",None).GetAwaiter().GetResult();
                Check(store.Count==6144 && store[0].Page==1 && store[6143].Page==32 && store.Cached<=4096,"async filter reads spilled results within the cache bound");
            }
        }
    }
}
