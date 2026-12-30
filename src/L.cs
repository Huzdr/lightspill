using System.Globalization;
using System.Windows.Markup;

namespace Lightspill;

/// Дві мови інтерфейсу: L.T("укр", "eng") у коді, {l:T 'укр', 'eng'} у XAML.
static class L
{
    public static bool Uk { get; private set; }

    public static void Set(string language) => Uk = language switch
    {
        "uk" => true,
        "en" => false,
        _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "uk" || CultureInfo.CurrentCulture.TwoLetterISOLanguageName == "uk",
    };

    public static string T(string uk, string en) => Uk ? uk : en;
}

sealed class TExtension(string uk, string en) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider _) => L.T(uk, en);
}
