using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nibras.Application.Admin;

/// <summary>
/// تقنيع القيم الحساسة في JSON سجل التدقيق (FR-ADM-07: «بلا أسرار»). يُطبَّق عند الكتابة وعند القراءة معًا،
/// فالسجلات القديمة المكتوبة قبله تُقنَّع أيضًا عند عرضها. المطابقة على أسماء الحقول لا القيم.
/// </summary>
public static class AuditRedactor
{
    public const string Mask = "***";

    private static readonly string[] Contains =
        ["password", "secret", "token", "apikey", "api_key", "authorization", "startcode", "cardnumber", "privatekey"];

    private static readonly HashSet<string> Exact = new(StringComparer.OrdinalIgnoreCase) { "otp", "code", "pin", "cvv", "cvc", "iban", "key" };

    public static bool IsSensitive(string name)
    {
        var n = name.Replace("-", "").Replace("_", "");
        return Exact.Contains(n) || Contains.Any(c => n.Contains(c.Replace("_", ""), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>يعيد JSON مقنَّعًا. النص غير الصالح كـJSON يُخفى كاملًا بدل تسريبه.</summary>
    public static string? Redact(string? json)
    {
        if (string.IsNullOrEmpty(json)) return json;
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (JsonException) { return JsonSerializer.Serialize(Mask); }
        Walk(node);
        return node?.ToJsonString();
    }

    private static void Walk(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(p => p.Key).ToList())
                {
                    if (IsSensitive(key)) o[key] = Mask;
                    else Walk(o[key]);
                }
                break;
            case JsonArray a:
                foreach (var item in a) Walk(item);
                break;
        }
    }
}
