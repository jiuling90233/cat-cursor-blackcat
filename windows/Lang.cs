using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

/// The Windows build is Simplified Chinese only.
static class Lang
{
    static readonly Dictionary<string, string> texts = Load();

    static Dictionary<string, string> Load()
    {
        using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("lang.zh-Hans.json"), Encoding.UTF8))
        {
            var json = new JavaScriptSerializer().DeserializeObject(r.ReadToEnd()) as Dictionary<string, object>;
            var lines = json["texts"] as Dictionary<string, object>;
            return lines.Where(p => p.Value is string).ToDictionary(p => p.Key, p => (string)p.Value);
        }
    }

    public static string L(string key, params string[] fill)
    {
        if (!(texts.TryGetValue(key + ".windows", out var s) || texts.TryGetValue(key, out s))) return key;
        return fill.Length == 0 ? s : Regex.Replace(s, @"\{([a-z]+)\}", m => { int i = System.Array.IndexOf(fill, m.Groups[1].Value); return i >= 0 && i % 2 == 0 ? fill[i + 1] : m.Value; });
    }

    public static string Font => "Segoe UI, Microsoft YaHei UI";
}
