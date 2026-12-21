namespace WebNovelPack.Core.Exporting;

public sealed class BookStyle
{
    public double Spacing { get; set; } = 0.5;
    public double Indent { get; set; }
    public double LineHeight { get; set; } = 1.4;
    public bool CenterHeading { get; set; } = true;
    public bool KeepNotes { get; set; } = true;
    public bool KeepAnnouncements { get; set; } = true;
    public bool KeepImages { get; set; } = true;
    public bool StackTables { get; set; }
    public bool RemovePromotions { get; set; } = true;
    public int ImagePercent { get; set; } = 100;
    public int SystemStyle { get; set; }
    public string SceneBreak { get; set; } = "* * *";

    public static BookStyle Preset(int index) => index switch
    {
        0 => new() { Spacing = 0.25, Indent = 1.2 },
        1 => new() { Spacing = 0, LineHeight = 1.2, Indent = 1, SystemStyle = 1 },
        2 => new() { Spacing = 0.8, LineHeight = 1.5, Indent = 0, SceneBreak = "◆" },
        3 => new() { StackTables = true, Indent = 0, Spacing = 0.6 },
        4 => new() { CenterHeading = false, Indent = 0, Spacing = 0.5, SystemStyle = 2 },
        _ => new()
    };

    internal string Css()
    {
        string system = SystemStyle switch
        {
            1 => "border-left: .12em solid; padding-left: .8em;",
            2 => "",
            _ => "border: .08em solid; padding: .6em;"
        };
        return FormattableString.Invariant($$"""
            body { line-height: {{Math.Clamp(LineHeight, 1, 3)}}; }
            h1 { page-break-before: always; font-size: 1.5em; margin: 1.8em 0 1em; text-align: {{(CenterHeading ? "center" : "left")}}; }
            p { margin: {{Math.Clamp(Spacing, 0, 4)}}em 0; text-indent: {{Math.Clamp(Indent, 0, 5)}}em; }
            h1 + p, .scene + p, li p, td p, .system p, .center, .right { text-indent: 0; }
            .scene, .center, .cover { text-align: center; text-indent: 0; }
            .scene { margin: 1.4em 0; }
            .right { text-align: right; }
            .note { font-size: .9em; margin: 1.5em 0; }
            .system { {{system}} margin: 1em 0; }
            .row { margin: .75em 0; }
            img { max-width: {{Math.Clamp(ImagePercent, 10, 100)}}%; height: auto; }
            .cover img { max-width: 100%; max-height: 95vh; }
            pre { white-space: pre-wrap; }
            table { width: 100%; border-collapse: collapse; }
            td, th { border: 1px solid; padding: .25em; overflow-wrap: anywhere; }
            blockquote { margin: 1em; }
            """);
    }
}
