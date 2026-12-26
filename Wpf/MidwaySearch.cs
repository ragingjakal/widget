using System.Text;
using static DesktopWidget.MidwayData;

namespace DesktopWidget;

internal static class MidwaySearch
{
    const string Ru="йцукенгшщзхъфывапролджэячсмитьбю";
    const string En="qwertyuiop[]asdfghjkl;'zxcvbnm,.";
    static string Switch(string s)
    {
        var b=new StringBuilder();
        foreach(char c in s)
        {
            int r=Ru.IndexOf(c),e=En.IndexOf(c);
            b.Append(r>=0?En[r]:e>=0?Ru[e]:c);
        }
        return b.ToString();
    }
    static string Key(string s)
    {
        var b=new StringBuilder();
        foreach(var c in s.ToLowerInvariant())
            if(char.IsLetterOrDigit(c)) b.Append(c=='ё'?'е':c);
        return b.ToString();
    }
    static readonly string[] Latin="a b v g d e zh z i y k l m n o p r s t u f h ts ch sh sch _ y _ e yu ya".Split(' ');
    static string Translit(string s)
    {
        var b=new StringBuilder();
        foreach(char c in s)
            if(c is >= 'а' and <= 'я') b.Append(Latin[c-'а']);
            else b.Append(c);
        return b.Replace("_","").ToString();
    }
    // Optimal string alignment distance including adjacent transpositions.
    static int Distance(string a,string b,int cutoff)
    {
        if(Math.Abs(a.Length-b.Length)>cutoff) return cutoff+1;
        Span<int> rows=stackalloc int[(b.Length+1)*3];
        int w=b.Length+1;
        for(int j=0;j<w;j++) rows[j]=j;
        for(int i=1;i<=a.Length;i++)
        {
            int cur=i%3*w,prev=(i-1)%3*w;
            rows[cur]=i;
            for(int j=1;j<w;j++)
            {
                int d=Math.Min(Math.Min(rows[cur+j-1],rows[prev+j])+1,rows[prev+j-1]+(a[i-1]==b[j-1]?0:1));
                if(i>1 && j>1 && a[i-1]==b[j-2] && a[i-2]==b[j-1])
                    d=Math.Min(d,rows[(i-2)%3*w+j-2]+1);
                rows[cur+j]=d;
            }
        }
        return rows[a.Length%3*w+b.Length];
    }

    internal sealed class Index
    {
        readonly List<(Pick pick,string[] keys)> rows=[];
        internal Index(MidwayData data,IEnumerable<Pick> choices)
        {
            foreach(var pick in choices.Distinct())
            {
                string alias=data.Catalog[pick.Type].GetValueOrDefault(pick.Name)?.Alias??"";
                var terms=new[]{pick.Name,alias}.Concat((pick.Name+" "+alias).Split([' ','•','/','-'],StringSplitOptions.RemoveEmptyEntries));
                rows.Add((pick,terms.Select(Key).Where(s=>s.Length>0).SelectMany(s=>new[]{s,Translit(s)}).Distinct().ToArray()));
            }
        }
        internal IEnumerable<Pick> Find(string query,string? type=null)
        {
            var clean=Key(query);
            var variants=new[]{clean,Key(Switch(query.ToLowerInvariant())),Translit(clean)}.Where(s=>s.Length>0).Distinct().ToArray();
            int Rank(string[] keys)
            {
                if(query.Trim()=="") return 0;
                int best=100;
                foreach(string q in variants)
                foreach(string key in keys)
                {
                    if(key==q) return 0;
                    if(key.StartsWith(q,StringComparison.Ordinal)) best=Math.Min(best,1);
                    else if(key.Contains(q,StringComparison.Ordinal)) best=Math.Min(best,2);
                    else if(best>2 && q.Length is >=3 and <=96)
                    {
                        int max=q.Length<6?1:q.Length<12?2:3;
                        int d=Distance(q,key,max);
                        if(d<=max) best=Math.Min(best,3+d);
                    }
                }
                return best;
            }
            return rows.Where(r=>type==null||r.pick.Type==type).Select(r=>(r.pick,rank:Rank(r.keys)))
                .Where(r=>r.rank<100).OrderBy(r=>r.rank).Select(r=>r.pick);
        }
    }
}
