using System.Windows.Markup;
using WhoDidThat.Core;

namespace WhoDidThat;

/// <summary>{me:T 'English text'} in XAML: the text in the chosen language.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class T(string text) : MarkupExtension
{
    [ConstructorArgument("text")] public string Text { get; } = text;
    public override object ProvideValue(IServiceProvider services) => Words.T(Text);
}
