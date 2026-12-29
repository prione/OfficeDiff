using System;
using System.Collections.Generic;
using System.Linq;

namespace OfficeDiff
{
    static partial class Tests
    {
        static string LongText(string name,string edit,bool next)
        {
            string same=String.Concat(Enumerable.Range(0,340).Select(i=>"継続する文章"+i+"。"));
            return Create(name+".docx",z=>Add(z,"word/document.xml",
                "<document xmlns='w'><body><p><r><t>契約の"+edit+"です。"+same+"</t></r></p>"+
                "<p><r><t>確認"+(next ? "乙" : "甲")+"</t></r></p></body></document>"));
        }

        static void TestWordReflow()
        {
            string original=LongText("long-original","案",false);
            foreach (var word in new[]{"","案の追記","変更履歴","追加の単語を含む長い修正文"})
            using (var s=new RenderSession())
            {
                s.Start(new[]{original,LongText("long-new"+Guid.NewGuid(),word,true)},None).GetAwaiter().GetResult();
                var changes=new List<Difference>();
                for (int i=1;i<=s.Pages;i++) changes.AddRange(s.ScanEntries(i,true,None).GetAwaiter().GetResult());
                Check(s.Pages>=2 && changes.Count==2 && changes[0].Page==1 && changes[1].Page==s.Pages &&
                    changes[1].Detail=="甲 → 乙","Word reflow "+word.Length+" "+String.Join(" / ",changes.Take(4).Select(c=>c.Detail)));
            }
        }
    }
}
