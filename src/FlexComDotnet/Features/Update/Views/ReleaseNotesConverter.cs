using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace FlexComDotnet.Features.Update.Views;

/// <summary>将发布说明排版为可选取、随应用主题变化的 WPF 文档。</summary>
public sealed class ReleaseNotesConverter : IValueConverter
{
    private static readonly MarkdownPipeline s_pipeline = new MarkdownPipelineBuilder().DisableHtml().Build();
    private static readonly FontFamily s_codeFont = new("Consolas, Microsoft YaHei UI");

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var document = new FlowDocument { FontSize = 13, PagePadding = new Thickness(0) };
        document.SetResourceReference(FlowDocument.ForegroundProperty, "TextPrimaryBrush");
        AddBlocks(Markdown.Parse(value as string ?? "", s_pipeline), document.Blocks);
        return document;
    }

    private static void AddBlocks(ContainerBlock source, BlockCollection target)
    {
        foreach (var block in source)
        {
            switch (block)
            {
                case ListBlock list:
                    var items = new List
                    {
                        MarkerStyle = list.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                        Padding = new Thickness(22, 0, 0, 0), Margin = new Thickness(0, 0, 0, 6)
                    };
                    if (list.IsOrdered && int.TryParse(list.OrderedStart, out var start) && start > 0)
                        items.StartIndex = start;
                    foreach (var item in list.OfType<ListItemBlock>())
                    {
                        var entry = new ListItem();
                        AddBlocks(item, entry.Blocks);
                        items.ListItems.Add(entry);
                    }
                    target.Add(items);
                    break;
                case QuoteBlock quote:
                    var section = new Section { BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(10, 0, 0, 0) };
                    section.SetResourceReference(Section.BorderBrushProperty, "BorderFocusBrush");
                    section.SetResourceReference(TextElement.ForegroundProperty, "TextSecondaryBrush");
                    AddBlocks(quote, section.Blocks);
                    target.Add(section);
                    break;
                case LeafBlock leaf:
                    var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 6) };
                    if (leaf is HeadingBlock heading)
                    {
                        paragraph.FontSize = heading.Level switch { 1 => 20, 2 => 17, _ => 15 };
                        paragraph.FontWeight = FontWeights.SemiBold;
                    }
                    if (leaf is CodeBlock code)
                    {
                        paragraph.FontFamily = s_codeFont;
                        paragraph.Inlines.Add(new Run(code.Lines.ToString()));
                    }
                    else if (leaf is ThematicBreakBlock)
                    {
                        paragraph.BorderThickness = new Thickness(0, 1, 0, 0);
                        paragraph.SetResourceReference(Paragraph.BorderBrushProperty, "BorderBrush");
                    }
                    else if (leaf.Inline is { } children)
                        AddInlines(children, paragraph.Inlines);
                    target.Add(paragraph);
                    break;
            }
        }
    }

    private static void AddInlines(ContainerInline source, InlineCollection target)
    {
        foreach (var inline in source)
        {
            switch (inline)
            {
                case EmphasisInline emphasis:
                    Span span = emphasis.DelimiterCount == 2 ? new Bold() : new Italic();
                    AddInlines(emphasis, span.Inlines);
                    target.Add(span);
                    break;
                case LinkInline { IsImage: false } link when WebUri(link.Url) is { } uri:
                    var hyperlink = CreateLink(uri);
                    AddInlines(link, hyperlink.Inlines);
                    target.Add(hyperlink);
                    break;
                case ContainerInline container:
                    AddInlines(container, target);
                    break;
                case AutolinkInline autoLink when WebUri(autoLink.Url) is { } url:
                    var automatic = CreateLink(url);
                    automatic.Inlines.Add(new Run(autoLink.Url));
                    target.Add(automatic);
                    break;
                case AutolinkInline autoLink:
                    target.Add(new Run(autoLink.Url));
                    break;
                case CodeInline code:
                    target.Add(new Run(code.Content) { FontFamily = s_codeFont });
                    break;
                case LineBreakInline line:
                    target.Add(line.IsHard ? new LineBreak() : new Run(" "));
                    break;
                case HtmlEntityInline entity:
                    target.Add(new Run(entity.Transcoded.ToString()));
                    break;
                case LiteralInline literal:
                    target.Add(new Run(literal.Content.ToString()));
                    break;
            }
        }
    }

    private static Uri? WebUri(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? uri : null;

    private static Hyperlink CreateLink(Uri uri)
    {
        var link = new Hyperlink { NavigateUri = uri, ToolTip = uri.AbsoluteUri };
        link.SetResourceReference(TextElement.ForegroundProperty, "PrimaryBrush");
        return link;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
