using System.Text;

namespace DukeApp.Core;

/// <summary>
/// 把 OCR 读到的文字对到具体藏品上。
/// 局内偶尔会完整揭示某件藏品，界面上会写出它的名字——这时候不用再猜，
/// 直接拿名字回库里查，查到就用它的真实价格。
/// </summary>
public static class ItemMatcher
{
    /// <summary>命中阈值：低于这个分数宁可不认。</summary>
    public const double Threshold = 0.72;

    /// <summary>在若干行 OCR 文字里找最像某件藏品的那一行。</summary>
    public static (Item Item, double Score, string Text)? Find(
        IEnumerable<string> lines, IReadOnlyList<Item> pool)
    {
        (Item Item, double Score, string Text)? best = null;

        foreach (var raw in lines)
        {
            var text = Normalize(raw);
            if (text.Length < 2 || text.Length > 30) continue;

            foreach (var item in pool)
            {
                var score = Similarity(text, Normalize(item.Name));
                if (score < Threshold) continue;
                if (best is null || score > best.Value.Score) best = (item, score, raw);
            }
        }

        return best;
    }

    /// <summary>去掉空白和标点，全角转半角，只留中日文、字母和数字。</summary>
    public static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            var c = ch switch
            {
                >= '！' and <= '～' => (char)(ch - 0xFEE0),   // 全角 ASCII
                '　' => ' ',
                _ => ch,
            };

            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }

        return sb.ToString();
    }

    /// <summary>相似度：完全相等 1.0，互相包含 0.95，其余按编辑距离折算。</summary>
    public static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 1.0;
        if (a.Contains(b) || b.Contains(a)) return 0.95;

        var distance = Distance(a, b);
        var len = Math.Max(a.Length, b.Length);
        return 1.0 - (double)distance / len;
    }

    private static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];

        for (var j = 0; j <= b.Length; j++) previous[j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
