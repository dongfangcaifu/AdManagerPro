using System.Text;

namespace AdManagerPro.Core.Utils;

/// <summary>
/// LDAP 过滤器值转义（RFC 4515）。防止用户输入破坏过滤器语法或注入。
/// 只转义值，不转义过滤器结构符号（如 & | ! =），调用方负责拼装。
/// </summary>
public static class LdapFilter
{
    public static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\5c"); break;
                case '*':  sb.Append("\\2a"); break;
                case '(':  sb.Append("\\28"); break;
                case ')':  sb.Append("\\29"); break;
                case '\0': sb.Append("\\00"); break;
                default:   sb.Append(c); break;
            }
        }
        return sb.ToString();
    }
}