using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen sheet-cells.test.ts:128, Ctrl+Shift+Arrow on a cached 20x5 grid.
    internal static async Task NativeXlsxGridJump()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-xlsx-grid-jump-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            var xlsx = Path.Combine(root, "fixture.xlsx");
            using (var archive = new ZipArchive(File.Create(xlsx), ZipArchiveMode.Create))
            {
                Put("[Content_Types].xml", """
                    <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                      <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                      <Default Extension="xml" ContentType="application/xml"/>
                      <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                    </Types>
                    """);
                Put("_rels/.rels", """
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                      <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                    </Relationships>
                    """);
                Put("xl/workbook.xml", """
                    <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                      xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                      <sheets><sheet name="Grid fixture" sheetId="1" r:id="sheet"/></sheets>
                    </workbook>
                    """);
                Put("xl/_rels/workbook.xml.rels", """
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                      <Relationship Id="sheet" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                    </Relationships>
                    """);
                Put("xl/worksheets/sheet1.xml", """
                    <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                      <sheetData>
                        <row r="1"> <c r="A1" t="inlineStr"><is><t>Grid header</t></is></c></row>
                        <row r="2"><c r="A2"><v>21</v></c><c r="B2"><v>22</v></c><c r="C2"><v>23</v></c><c r="D2"><v>24</v></c><c r="E2"><v>25</v></c></row>
                        <row r="3"><c r="A3"><v>31</v></c><c r="B3"><v>32</v></c><c r="C3"><v>33</v></c><c r="D3"><v>34</v></c><c r="E3"><v>35</v></c></row>
                        <row r="4"><c r="A4"><v>41</v></c><c r="B4"><v>42</v></c><c r="C4"><v>43</v></c><c r="D4"><v>44</v></c><c r="E4"><v>45</v></c></row>
                        <row r="5"><c r="A5"><v>51</v></c><c r="B5"><v>52</v></c><c r="C5"><v>53</v></c><c r="D5"><v>54</v></c><c r="E5"><v>55</v></c></row>
                        <row r="6"><c r="A6"><v>61</v></c><c r="B6"><v>62</v></c><c r="C6"><v>63</v></c><c r="D6"><v>64</v></c><c r="E6"><v>65</v></c></row>
                        <row r="7"><c r="A7"><v>71</v></c><c r="B7"><v>72</v></c><c r="C7"><v>73</v></c><c r="D7"><v>74</v></c><c r="E7"><v>75</v></c></row>
                        <row r="8"><c r="A8"><v>81</v></c><c r="B8"><v>82</v></c><c r="C8"><v>83</v></c><c r="D8"><v>84</v></c><c r="E8"><v>85</v></c></row>
                        <row r="9"><c r="A9"><v>91</v></c><c r="B9"><v>92</v></c><c r="C9"><v>93</v></c><c r="D9"><v>94</v></c><c r="E9"><v>95</v></c></row>
                        <row r="10"><c r="A10"><v>101</v></c><c r="B10"><v>102</v></c><c r="C10"><v>103</v></c><c r="D10"><v>104</v></c><c r="E10"><v>105</v></c></row>
                        <row r="11"><c r="A11"><v>111</v></c><c r="B11"><v>112</v></c><c r="C11"><v>113</v></c><c r="D11"><v>114</v></c><c r="E11"><v>115</v></c></row>
                        <row r="12"><c r="A12"><v>121</v></c><c r="B12"><v>122</v></c><c r="C12"><v>123</v></c><c r="D12"><v>124</v></c><c r="E12"><v>125</v></c></row>
                        <row r="13"><c r="A13"><v>131</v></c><c r="B13"><v>132</v></c><c r="C13"><v>133</v></c><c r="D13"><v>134</v></c><c r="E13"><v>135</v></c></row>
                        <row r="14"><c r="A14"><v>141</v></c><c r="B14"><v>142</v></c><c r="C14"><v>143</v></c><c r="D14"><v>144</v></c><c r="E14"><v>145</v></c></row>
                        <row r="15"><c r="A15"><v>151</v></c><c r="B15"><v>152</v></c><c r="C15"><v>153</v></c><c r="D15"><v>154</v></c><c r="E15"><v>155</v></c></row>
                        <row r="16"><c r="A16"><v>161</v></c><c r="B16"><v>162</v></c><c r="C16"><v>163</v></c><c r="D16"><v>164</v></c><c r="E16"><v>165</v></c></row>
                        <row r="17"><c r="A17"><v>171</v></c><c r="B17"><v>172</v></c><c r="C17"><v>173</v></c><c r="D17"><v>174</v></c><c r="E17"><v>175</v></c></row>
                        <row r="18"><c r="A18"><v>181</v></c><c r="B18"><v>182</v></c><c r="C18"><v>183</v></c><c r="D18"><v>184</v></c><c r="E18"><v>185</v></c></row>
                        <row r="19"><c r="A19"><v>191</v></c><c r="B19"><v>192</v></c><c r="C19"><v>193</v></c><c r="D19"><v>194</v></c><c r="E19"><v>195</v></c></row>
                        <row r="20"><c r="A20"><v>201</v></c><c r="B20"><v>202</v></c><c r="C20"><v>203</v></c><c r="D20"><v>204</v></c><c r="E20"><v>205</v></c></row>
                      </sheetData>
                      <mergeCells count="1"><mergeCell ref="A1:E1"/></mergeCells>
                    </worksheet>
                    """);
                void Put(string name, string content)
                {
                    using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                    writer.Write(content);
                }
            }
            var bytes = File.ReadAllBytes(xlsx);
            // This persistent fixture must never start provider discovery or
            // update traffic. Configure the empty local picker before the VM.
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:xlsx-grid-jump-fixture", root);
            var thread = store.CreateThread("xlsx-grid-jump-fixture", "Fixture", "Read-only worksheet", Selection);
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "inert fixture process explicitly disables app updates before constructing persistent workspace");
            vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm.Settings, null);
            vm.ActiveThread = thread;
            var inspector = new RightPanelTabs();
            var xlsxChip = new InlineFileChip { File = new(Path.GetFileName(xlsx), xlsx, null, "", "DOC") };
            var links = new StackPanel { Children = { xlsxChip } };
            var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 1120, Height = 740, Content = host, DataContext = vm };
            window.Show();
            window.Activate();
            Pump(160);
            Press((Button)xlsxChip.Content!, "physical authorized local XLSX chip");
            var fileLines = inspector.FindControl<ItemsControl>("FileLines")!;
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == xlsx && fileLines.IsEffectivelyVisible &&
                fileLines.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                    line.IsEffectivelyVisible && line.Text is { } text && text.Contains("Grid header", StringComparison.Ordinal)) &&
                fileLines.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                    line.IsEffectivelyVisible && line.Text is { } text &&
                    text.Contains("42", StringComparison.Ordinal) && text.Contains("45", StringComparison.Ordinal)) &&
                vm.InspectorFileText.Contains("205", StringComparison.Ordinal),
                "the exact owned single-sheet workbook already opens in the mounted native read-only text preview");
            Require(!vm.InspectorFileText.Contains("1+1", StringComparison.Ordinal) && !vm.CanStartInspectorTextEdit &&
                !vm.IsInspectorTextEditing && File.ReadAllBytes(xlsx).SequenceEqual(bytes),
                "preflight proves original cached values and no formula or file editing");
            var toggle = inspector.FindControl<Button>("InspectorXlsxGridToggle")!;
            Press(toggle, "physical XLSX grid toggle");
            var grid = inspector.FindControl<Control>("InspectorXlsxGrid")!;
            var address = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellAddress")!;
            var value = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellValue")!;
            var copy = inspector.FindControl<Button>("InspectorXlsxCopyCell")!;
            WaitFor(() => grid.IsEffectivelyVisible && !fileLines.IsEffectivelyVisible && address.Text == "A1",
                "grid mounts from the same cached sheet");
            Press(Cell("A1"), "physical merged title anchor");
            Require(address.Text == "A1" && value.Text == "Grid header" && copy.IsEffectivelyEnabled &&
                SelectedExactly("A1", "B1", "C1", "D1", "E1"), "merged A1:E1 title is mounted and selected");
            Shift(Key.Down, PhysicalKey.ArrowDown);
            Require(address.Text == "A1:A2" && Cell("A2").Classes.Contains("selected") &&
                !Cell("A20").Classes.Contains("selected") && !copy.IsEffectivelyEnabled,
                "existing physical Shift+Down selects a single next row without jumping");
            Press(Cell("A1"), "restore exact merged title anchor");
            Require(address.Text == "A1" && File.ReadAllBytes(xlsx).SequenceEqual(bytes), "old fixture owns exact grid and untouched workbook");
            Console.WriteLine("native XLSX grid jump preflight: actual cached 20x5 grid, merged A1:E1 title, plain Shift+Down verified, exact A1 restored");
            ControlShift(Key.Down, PhysicalKey.ArrowDown);
            var afterDown = address.Text;
            ControlShift(Key.Right, PhysicalKey.ArrowRight);
            var afterRight = address.Text;
            if (afterDown == "A1" && afterRight == "A1" && !Cell("E20").Classes.Contains("selected"))
                Console.WriteLine("native XLSX grid jump old outcome: physical Ctrl+Shift+Down and Right ignored from merged A1");
            Require(afterDown == "A1:A20" && afterRight == "A1:E20" &&
                Cell("A20").Classes.Contains("selected") && Cell("E20").Classes.Contains("selected") &&
                !copy.IsEffectivelyEnabled && value.Text == "" && File.ReadAllBytes(xlsx).SequenceEqual(bytes) &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "native XLSX grid jump red: Ctrl+Shift+Down reaches A20 and Right reaches E20 without moving anchor or writing");
            Console.WriteLine("native XLSX grid jump accepted: exact cached A1:A20 then A1:E20, no clipboard range or workbook writes");

            bool SelectedExactly(params string[] expected) =>
                Cells().Where(button => button.Classes.Contains("selected")).Select(AutomationProperties.GetName)
                    .OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(expected.OrderBy(name => name, StringComparer.Ordinal));
            void Shift(Key key, PhysicalKey physical) => Arrow(key, physical, RawInputModifiers.Shift);
            void ControlShift(Key key, PhysicalKey physical) => Arrow(key, physical, RawInputModifiers.Control | RawInputModifiers.Shift);
            IEnumerable<Button> Cells() => grid.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("xlsxGridCell"));
            Button Cell(string label)
            {
                Button? found = null;
                WaitFor(() => (found = Cells().SingleOrDefault(button => AutomationProperties.GetName(button) == label)) is not null,
                    $"visible physical worksheet cell {label}");
                return found!;
            }
            void Arrow(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                Require(window!.FocusManager?.GetFocusedElement() is Visual focused &&
                    (ReferenceEquals(focused, grid) || grid.IsVisualAncestorOf(focused)), "the actual grid owns keyboard focus");
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
                Pump(100);
            }
            void Press(Button button, string reason)
            {
                button.BringIntoView();
                Point? hit = null;
                WaitFor(() =>
                {
                    if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || button.Bounds.Width <= 0 || button.Bounds.Height <= 0 ||
                        button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window!) is not { } point ||
                        window!.InputHitTest(point) is not Visual visual ||
                        !(ReferenceEquals(button, visual) || button.IsVisualAncestorOf(visual))) return false;
                    hit = point;
                    return true;
                }, reason);
                window!.MouseMove(hit!.Value);
                window.MouseDown(hit.Value, MouseButton.Left);
                window.MouseUp(hit.Value, MouseButton.Left);
                Pump(120);
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, []);
            fixture.Delete(recursive: true);
        }
    }
}
