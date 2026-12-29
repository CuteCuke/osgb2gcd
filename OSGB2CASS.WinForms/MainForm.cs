using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace OSGB2CASS.WinForms;

public sealed class MainForm : Form
{
    TextBox input = new() { Dock=DockStyle.Fill };
    TextBox landCoverImage = new() { Dock=DockStyle.Fill };
    TextBox output = new() { Dock=DockStyle.Fill };
    TextBox engine = new() { Dock=DockStyle.Fill };
    TextBox dwgConverter = new() { Dock=DockStyle.Fill };
    ComboBox outputFormat = new() { DropDownStyle=ComboBoxStyle.DropDownList, Width=190 };
    ComboBox dwgVersion = new() { DropDownStyle=ComboBoxStyle.DropDownList, Width=240 };
    ComboBox crestToeSelection = new() { DropDownStyle=ComboBoxStyle.DropDownList, Width=190 };
    ComboBox polygonBoundaryPointSelection = new() { DropDownStyle=ComboBoxStyle.DropDownList, Width=190 };
    NumericUpDown spacing = new() { DecimalPlaces=2, Minimum=0.05M, Maximum=100M, Increment=0.05M, Value=0.50M, Width=88 };
    NumericUpDown heightDifferenceThreshold = new() { DecimalPlaces=2, Minimum=0.01M, Maximum=5M, Increment=0.05M, Value=0.20M, Width=70 };
    NumericUpDown outlierDifferenceThreshold = new() { DecimalPlaces=2, Minimum=0.10M, Maximum=100M, Increment=0.10M, Value=1.00M, Width=78 };
    NumericUpDown spacingGrowthFactor = new() { DecimalPlaces=2, Minimum=1.25M, Maximum=10M, Increment=0.25M, Value=2M, Width=70 };
    NumericUpDown maximumSpacing = new() { DecimalPlaces=2, Minimum=0.50M, Maximum=100M, Increment=0.10M, Value=3M, Width=88 };
    NumericUpDown minimumPointSpacing = new() { DecimalPlaces=2, Minimum=0.05M, Maximum=100M, Increment=0.05M, Value=0.50M, Width=88 };
    NumericUpDown highDifferenceMinimumSpacing = new() { DecimalPlaces=2, Minimum=0.05M, Maximum=100M, Increment=0.05M, Value=0.50M, Width=88 };
    NumericUpDown crestLineSpacing = new() { DecimalPlaces=2, Minimum=0.05M, Maximum=100M, Increment=0.05M, Value=0.50M, Width=88 };
    NumericUpDown crestPerpendicularMaxDistance = new() { DecimalPlaces=2, Minimum=0.25M, Maximum=100M, Increment=0.25M, Value=3M, Width=88 };
    NumericUpDown polygonBoundaryMappingDistance = new() { DecimalPlaces=2, Minimum=0M, Maximum=100M, Increment=0.10M, Value=1M, Width=88 };
    readonly List<List<PointF>> manualRegions=new();
    readonly List<List<PointF>> manualCrestLines=new();
    string? manualRegionsImagePath;
    decimal shapeLineDisplayWidth=1M;
    Button run = new() { Text="逐级补缺并生成文件", AutoSize=true };
    Button browseInput = new() { Text="选择文件夹..." };
    Button browseInputFile = new() { Text="选择单个 OSGB..." };
    Button browseLandCoverImage = new() { Text="选择影像..." };
    Button editManualRegions = new() { Text="在影像上圈选...", AutoSize=true };
    Button clearManualRegions = new() { Text="清除", AutoSize=true };
    Label manualRegionStatus = new() { Text="未设置（使用自动分类）", AutoSize=true, Padding=new Padding(0,7,0,0) };
    Button browseOutput = new() { Text="输出文件..." };
    Button browseEngine = new() { Text="选择解析器..." };
    Button browseDwgConverter = new() { Text="选择转换器..." };
    TextBox log = new() { Multiline=true, ScrollBars=ScrollBars.Vertical, Dock=DockStyle.Fill, ReadOnly=true, Font=new Font("Consolas",9) };
    ProgressBar progress = new() { Dock=DockStyle.Fill, Style=ProgressBarStyle.Marquee, Visible=false };
    readonly System.Windows.Forms.Timer settingsSaveTimer=new() { Interval=400 };
    bool loadingSettings;

    public MainForm()
    {
        Text="OSGB 高程点生成工具"; Width=1100; Height=900; MinimumSize=new Size(920,780);
        var table=new TableLayoutPanel { Dock=DockStyle.Fill, Padding=new Padding(12), ColumnCount=3, RowCount=10 };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,135));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var inputBrowseControls=new FlowLayoutPanel { Dock=DockStyle.Fill,WrapContents=false,AutoSize=true };
        inputBrowseControls.Controls.Add(browseInput);
        inputBrowseControls.Controls.Add(browseInputFile);
        AddRow(table,0,"OSGB 文件/文件夹",input,inputBrowseControls);
        AddRow(table,1,"筛选影像 GeoTIFF",landCoverImage,browseLandCoverImage);
        var regionControls=new FlowLayoutPanel { Dock=DockStyle.Fill, WrapContents=false };
        regionControls.Controls.Add(manualRegionStatus);
        regionControls.Controls.Add(clearManualRegions);
        AddRow(table,2,"手动保留范围",regionControls,editManualRegions);
        AddRow(table,3,"输出文件",output,browseOutput);
        table.Controls.Add(new Label{Text="DWG 转换器（可选）",AutoSize=true,Padding=new Padding(0,9,0,0)},0,4);
        table.Controls.Add(dwgConverter,1,4);
        table.Controls.Add(browseDwgConverter,2,4);
        table.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
        AddRow(table,5,"OSG 解析器 EXE",engine,browseEngine);
        var opts=new TableLayoutPanel {
            Dock=DockStyle.Fill, ColumnCount=3, RowCount=14, Padding=new Padding(0,2,0,2)
        };
        opts.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,150));
        opts.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,200));
        opts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int row=0;row<13;row++) opts.RowStyles.Add(new RowStyle(SizeType.Absolute,34));
        opts.RowStyles.Add(new RowStyle(SizeType.Absolute,38));
        AddSettingRow(opts,0,"输出格式",outputFormat,"DWG 需要 ODA 转换器；版本在下方选择。");
        AddSettingRow(opts,1,"密集间距（米）",spacing,"起伏区域的基础采样网格；越小点越密。");
        AddSettingRow(opts,2,"相邻高差（米）",heightDifferenceThreshold,"识别坡面；保留顶/脚特征，剔除单调坡中间点。");
        AddSettingRow(opts,3,"孤立高差（米）",outlierDifferenceThreshold,"孤立高程需有邻格支撑；值越大越宽松。");
        AddSettingRow(opts,4,"间距倍率",spacingGrowthFactor,"平缓区域逐级变稀的倍数；越大变稀越快。");
        AddSettingRow(opts,5,"最大间距（米）",maximumSpacing,"平坦区域最终间距上限；越大点越稀。");
        AddSettingRow(opts,6,"最小点间距（米）",minimumPointSpacing,"高差不超过阈值时使用；更近的点过滤。");
        AddSettingRow(opts,7,"高差边界最小间距（米）",highDifferenceMinimumSpacing,"任意近邻点高差超阈值时，按此距离过滤。");
        AddSettingRow(opts,8,"坎线采样间距（米）",crestLineSpacing,"左右坎顶、左右坡脚分别按此水平间距筛选。");
        AddSettingRow(opts,9,"坎线垂线最大距离（米）",crestPerpendicularMaxDistance,"断面分箱遇到多重高程时取最高点，再搜索坡脚。");
        AddSettingRow(opts,10,"范围边界多映射距离（米）",polygonBoundaryMappingDistance,"距手绘多边形边界此范围内取低点，其余区域取高点。");
        crestToeSelection.Items.AddRange(new object[]{"最近局部低点（无就不添加）","最远局部低点"});
        crestToeSelection.SelectedIndex=0;
        AddSettingRow(opts,11,"坎底选择方式",crestToeSelection,"选择垂线剖面上最近或最远的局部低点。");
        polygonBoundaryPointSelection.Items.AddRange(new object[]{"不做处理","优先在多边形边界取点"});
        polygonBoundaryPointSelection.SelectedIndex=0;
        AddSettingRow(opts,12,"最外沿点位置",polygonBoundaryPointSelection,"选择保持当前采样方式，或优先取边界附近地形点并将其 XY 放到多边形边线上。");
        opts.Controls.Add(run,0,13);
        opts.SetColumnSpan(run,3);
        run.Anchor=AnchorStyles.Right;
        outputFormat.Items.AddRange(new object[] { "DXF", "DWG（需 ODA 转换器）" });
        outputFormat.SelectedIndex=0;
        table.Controls.Add(new Label{Text="生成设置",AutoSize=true,Padding=new Padding(0,7,0,0)},0,6);
        table.Controls.Add(opts,1,6); table.SetColumnSpan(opts,2);
        var dwgVersionLabel=new Label{Text="DWG 版本",AutoSize=true,Padding=new Padding(0,9,0,0)};
        var dwgVersionInfoLabel=new Label {
            Text="仅 DWG 输出生效；旧版兼容性较好，新版文件通常更小。",
            AutoSize=true,Padding=new Padding(0,9,0,0)
        };
        table.Controls.Add(dwgVersionLabel,0,7);
        table.Controls.Add(dwgVersion,1,7);
        table.Controls.Add(dwgVersionInfoLabel,2,7);
        dwgVersion.DisplayMember=nameof(DwgVersionOption.Label);
        dwgVersion.Items.AddRange(new object[] {
            new DwgVersionOption("AutoCAD R12 (AC1009)","ACAD12"),
            new DwgVersionOption("AutoCAD R13 (AC1012)","ACAD13"),
            new DwgVersionOption("AutoCAD R14 (AC1014)","ACAD14"),
            new DwgVersionOption("AutoCAD 2000 (AC1015)","ACAD2000"),
            new DwgVersionOption("AutoCAD 2004 (AC1018)","ACAD2004"),
            new DwgVersionOption("AutoCAD 2007 (AC1021)","ACAD2007"),
            new DwgVersionOption("AutoCAD 2010 (AC1024)","ACAD2010"),
            new DwgVersionOption("AutoCAD 2013 (AC1027)","ACAD2013"),
            new DwgVersionOption("AutoCAD 2018 (AC1032)","ACAD2018")
        });
        dwgVersion.SelectedIndex=4;
        table.Controls.Add(new Label{Text="运行状态",AutoSize=true},0,8);
        table.Controls.Add(progress,1,8); table.SetColumnSpan(progress,2);
        table.Controls.Add(new Label{Text="日志",AutoSize=true},0,9);
        table.Controls.Add(log,1,9); table.SetColumnSpan(log,2);
        table.RowStyles.Add(new RowStyle(SizeType.Absolute,486));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute,18));
        table.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        dwgVersionLabel.Visible=false;
        dwgVersion.Visible=false;
        dwgVersionInfoLabel.Visible=false;
        table.RowStyles[7].Height=0;
        Controls.Add(table);
        browseInput.Click += (_,_)=>ChooseInput();
        browseInputFile.Click += (_,_)=>ChooseInputFile();
        browseLandCoverImage.Click += (_,_)=>ChooseLandCoverImage();
        editManualRegions.Click += async (_,_)=>await EditManualRegions();
        clearManualRegions.Click += (_,_)=>ClearManualRegions();
        browseOutput.Click += (_,_)=>ChooseOutput();
        browseEngine.Click += (_,_)=>ChooseEngine();
        browseDwgConverter.Click += (_,_)=>ChooseDwgConverter();
        outputFormat.SelectedIndexChanged += (_,_)=> {
            UpdateOutputExtension();
            bool showDwgVersion=outputFormat.SelectedIndex==1;
            dwgVersionLabel.Visible=showDwgVersion;
            dwgVersion.Visible=showDwgVersion;
            dwgVersionInfoLabel.Visible=showDwgVersion;
            table.RowStyles[7].Height=showDwgVersion?42:0;
        };
        run.Click += async (_,_)=>await RunPipeline();
        spacing.ValueChanged+=(_,_)=> {
            maximumSpacing.Minimum=spacing.Value;
            if(maximumSpacing.Value<spacing.Value) maximumSpacing.Value=spacing.Value;
        };
        string? defaultEnginePath=FindDefaultEnginePath();
        engine.Text=defaultEnginePath ?? "";
        landCoverImage.Text=FindDefaultLandCoverImage() ?? "";
        output.Text=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"osgb高程点.dxf");
        dwgConverter.Text=FindOdaFileConverter() ?? "";
        AttachSettingsPersistence();
        settingsSaveTimer.Tick+=(_,_)=> {
            settingsSaveTimer.Stop();
            SaveSettingsNow();
        };
        FormClosing+=(_,_)=> {
            settingsSaveTimer.Stop();
            SaveSettingsNow(showError:true);
        };
        FormClosed+=(_,_)=>settingsSaveTimer.Dispose();
        LoadSettings();
        if(!File.Exists(engine.Text)&&defaultEnginePath!=null)
            engine.Text=defaultEnginePath;
        Log("就绪。优先采用最高可用 LOD，逐级用低层级补缺；起伏区域加密采样，平坦区域降低密度。");
        if(File.Exists(engine.Text)) Log($"当前 OSG 解析器：{engine.Text}");
        else Log("未自动找到 OSG 解析器；手动选择一次后会记住路径。");
    }
    static void AddRow(TableLayoutPanel t,int row,string caption,Control field,Control button)
    {
        t.Controls.Add(new Label{Text=caption,AutoSize=true,Padding=new Padding(0,9,0,0)},0,row);
        t.Controls.Add(field,1,row); t.Controls.Add(button,2,row);
        t.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
    }
    static void AddSettingRow(TableLayoutPanel table,int row,string caption,Control editor,string explanation)
    {
        table.Controls.Add(new Label {
            Text=caption,AutoSize=false,Dock=DockStyle.Fill,
            TextAlign=ContentAlignment.MiddleLeft
        },0,row);
        table.Controls.Add(editor,1,row);
        table.Controls.Add(new Label {
            Text=explanation,AutoSize=false,Dock=DockStyle.Fill,
            TextAlign=ContentAlignment.MiddleLeft,ForeColor=SystemColors.GrayText,
            Padding=new Padding(8,0,0,0)
        },2,row);
    }
    static string SettingsFilePath=>Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OSGB2CASS","settings.json");

    void AttachSettingsPersistence()
    {
        foreach(TextBox textBox in new[]{input,landCoverImage,output,engine,dwgConverter})
            textBox.TextChanged+=(_,_)=>ScheduleSettingsSave();
        foreach(NumericUpDown editor in new[]{
                    spacing,heightDifferenceThreshold,outlierDifferenceThreshold,spacingGrowthFactor,
                    maximumSpacing,minimumPointSpacing,highDifferenceMinimumSpacing,crestLineSpacing,
                    crestPerpendicularMaxDistance,polygonBoundaryMappingDistance})
            editor.ValueChanged+=(_,_)=>ScheduleSettingsSave();
        crestToeSelection.SelectedIndexChanged+=(_,_)=>ScheduleSettingsSave();
        polygonBoundaryPointSelection.SelectedIndexChanged+=(_,_)=>ScheduleSettingsSave();
        outputFormat.SelectedIndexChanged+=(_,_)=>ScheduleSettingsSave();
        dwgVersion.SelectedIndexChanged+=(_,_)=>ScheduleSettingsSave();
    }

    void ScheduleSettingsSave()
    {
        if(loadingSettings) return;
        settingsSaveTimer.Stop();
        settingsSaveTimer.Start();
    }

    void LoadSettings()
    {
        loadingSettings=true;
        try {
            string path=SettingsFilePath;
            if(!File.Exists(path)) return;
            PersistedSettings? saved=JsonSerializer.Deserialize<PersistedSettings>(File.ReadAllText(path));
            if(saved==null) {
                Log("已保存设置为空，继续使用默认值。");
                return;
            }
            if(saved.Version!=1) {
                Log($"已保存设置版本 {saved.Version} 不受支持，继续使用默认值。");
                return;
            }

            if(saved.InputFolder!=null) input.Text=saved.InputFolder;
            if(saved.LandCoverImage!=null) landCoverImage.Text=saved.LandCoverImage;
            if(saved.OutputPath!=null) output.Text=saved.OutputPath;
            if(saved.EnginePath!=null) engine.Text=saved.EnginePath;
            if(saved.DwgConverterPath!=null) dwgConverter.Text=saved.DwgConverterPath;

            SetNumericValue(spacing,saved.DenseSpacing);
            SetNumericValue(heightDifferenceThreshold,saved.HeightDifferenceThreshold);
            SetNumericValue(outlierDifferenceThreshold,saved.OutlierDifferenceThreshold);
            SetNumericValue(spacingGrowthFactor,saved.SpacingGrowthFactor);
            SetNumericValue(maximumSpacing,saved.MaximumSpacing);
            SetNumericValue(minimumPointSpacing,saved.MinimumPointSpacing);
            SetNumericValue(highDifferenceMinimumSpacing,saved.HighDifferenceMinimumSpacing);
            SetNumericValue(crestLineSpacing,saved.CrestLineSpacing);
            SetNumericValue(crestPerpendicularMaxDistance,saved.CrestPerpendicularMaxDistance);
            SetNumericValue(polygonBoundaryMappingDistance,saved.PolygonBoundaryMappingDistance);
            if(saved.CrestToeSelectionIndex.HasValue&&
               saved.CrestToeSelectionIndex.Value>=0&&
               saved.CrestToeSelectionIndex.Value<crestToeSelection.Items.Count)
                crestToeSelection.SelectedIndex=saved.CrestToeSelectionIndex.Value;
            if(saved.PolygonBoundaryPointSelectionIndex.HasValue&&
               saved.PolygonBoundaryPointSelectionIndex.Value>=0&&
               saved.PolygonBoundaryPointSelectionIndex.Value<polygonBoundaryPointSelection.Items.Count)
                polygonBoundaryPointSelection.SelectedIndex=saved.PolygonBoundaryPointSelectionIndex.Value;

            if(saved.OutputFormatIndex.HasValue&&
               saved.OutputFormatIndex.Value>=0&&saved.OutputFormatIndex.Value<outputFormat.Items.Count)
                outputFormat.SelectedIndex=saved.OutputFormatIndex.Value;
            if(!string.IsNullOrWhiteSpace(saved.DwgVersionCode)) {
                DwgVersionOption? version=dwgVersion.Items.OfType<DwgVersionOption>()
                    .FirstOrDefault(option=>option.Code==saved.DwgVersionCode);
                if(version!=null) dwgVersion.SelectedItem=version;
            }

            bool sameImage=false;
            if(!string.IsNullOrWhiteSpace(saved.ManualRegionsImagePath)&&
               !string.IsNullOrWhiteSpace(landCoverImage.Text)) {
                try { sameImage=SamePath(saved.ManualRegionsImagePath,landCoverImage.Text); }
                catch(ArgumentException) { }
                catch(NotSupportedException) { }
            }
            if(sameImage&&TryRestoreManualShapes(saved,out List<List<PointF>> regions,
                                                  out List<List<PointF>> crestLines)) {
                manualRegions.AddRange(regions);
                manualCrestLines.AddRange(crestLines);
                manualRegionsImagePath=Path.GetFullPath(landCoverImage.Text.Trim());
                manualRegionStatus.Text=$"范围 {manualRegions.Count} 个，坎线 {manualCrestLines.Count} 条";
            } else if(saved.ManualRegions?.Count>0||saved.ManualCrestLines?.Count>0) {
                Log("已保存的手绘范围与当前影像不匹配或数据无效，未恢复手绘图形。");
            }
            decimal? savedLineWidth=saved.ShapeLineDisplayWidth??saved.CrestLineDisplayWidth;
            if(savedLineWidth.HasValue)
                shapeLineDisplayWidth=Math.Clamp(savedLineWidth.Value,0.25M,5M);
        } catch(JsonException ex) {
            Log("读取上次设置失败（设置文件格式无效）："+ex.Message);
        } catch(IOException ex) {
            Log("读取上次设置失败："+ex.Message);
        } catch(UnauthorizedAccessException ex) {
            Log("读取上次设置失败："+ex.Message);
        } finally {
            loadingSettings=false;
        }
    }

    static bool TryRestoreManualShapes(PersistedSettings saved,out List<List<PointF>> regions,
                                       out List<List<PointF>> crestLines)
    {
        regions=new List<List<PointF>>();
        crestLines=new List<List<PointF>>();
        if(saved.ManualRegions==null||saved.ManualRegions.Count==0) return false;
        if(saved.ManualRegions.Any(region=>region==null||region.Count<3||
                region.Any(point=>point==null||!float.IsFinite(point.X)||!float.IsFinite(point.Y)||
                                  point.X<0||point.X>1||point.Y<0||point.Y>1)))
            return false;
        if(saved.ManualCrestLines?.Any(line=>line==null||line.Count<2||
                line.Any(point=>point==null||!float.IsFinite(point.X)||!float.IsFinite(point.Y)||
                                point.X<0||point.X>1||point.Y<0||point.Y>1))==true)
            return false;
        regions.AddRange(saved.ManualRegions.Select(region=>
            region.Select(point=>new PointF(point.X,point.Y)).ToList()));
        if(saved.ManualCrestLines!=null)
            crestLines.AddRange(saved.ManualCrestLines.Select(line=>
                line.Select(point=>new PointF(point.X,point.Y)).ToList()));
        return true;
    }

    static void SetNumericValue(NumericUpDown control,decimal? value)
    {
        if(value.HasValue)
            control.Value=Math.Clamp(value.Value,control.Minimum,control.Maximum);
    }

    PersistedSettings CaptureSettings()=>new() {
        InputFolder=input.Text,
        LandCoverImage=landCoverImage.Text,
        OutputPath=output.Text,
        EnginePath=engine.Text,
        DwgConverterPath=dwgConverter.Text,
        OutputFormatIndex=outputFormat.SelectedIndex,
        DwgVersionCode=(dwgVersion.SelectedItem as DwgVersionOption)?.Code,
        CrestToeSelectionIndex=crestToeSelection.SelectedIndex,
        PolygonBoundaryPointSelectionIndex=polygonBoundaryPointSelection.SelectedIndex,
        DenseSpacing=spacing.Value,
        HeightDifferenceThreshold=heightDifferenceThreshold.Value,
        OutlierDifferenceThreshold=outlierDifferenceThreshold.Value,
        SpacingGrowthFactor=spacingGrowthFactor.Value,
        MaximumSpacing=maximumSpacing.Value,
        MinimumPointSpacing=minimumPointSpacing.Value,
        HighDifferenceMinimumSpacing=highDifferenceMinimumSpacing.Value,
        CrestLineSpacing=crestLineSpacing.Value,
        CrestPerpendicularMaxDistance=crestPerpendicularMaxDistance.Value,
        PolygonBoundaryMappingDistance=polygonBoundaryMappingDistance.Value,
        ShapeLineDisplayWidth=shapeLineDisplayWidth,
        CrestLineDisplayWidth=shapeLineDisplayWidth,
        ManualRegionsImagePath=manualRegionsImagePath,
        ManualRegions=manualRegions.Select(region=>region.Select(point=>
            new SavedPoint { X=point.X,Y=point.Y }).ToList()).ToList(),
        ManualCrestLines=manualCrestLines.Select(line=>line.Select(point=>
            new SavedPoint { X=point.X,Y=point.Y }).ToList()).ToList()
    };

    void SaveSettingsNow(bool showError=false)
    {
        if(loadingSettings) return;
        string? temporaryPath=null;
        try {
            string path=SettingsFilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            temporaryPath=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            string json=JsonSerializer.Serialize(CaptureSettings(),new JsonSerializerOptions { WriteIndented=true });
            File.WriteAllText(temporaryPath,json,new UTF8Encoding(false));
            File.Move(temporaryPath,path,true);
        } catch(IOException ex) {
            ReportSettingsSaveFailure(ex,showError);
        } catch(UnauthorizedAccessException ex) {
            ReportSettingsSaveFailure(ex,showError);
        } finally {
            if(temporaryPath!=null&&File.Exists(temporaryPath)) {
                try { File.Delete(temporaryPath); }
                catch(IOException ex) { Log("清理设置临时文件失败："+ex.Message); }
                catch(UnauthorizedAccessException ex) { Log("清理设置临时文件失败："+ex.Message); }
            }
        }
    }

    void ReportSettingsSaveFailure(Exception error,bool showError)
    {
        string message="保存设置失败："+error.Message;
        Log(message);
        if(showError) MessageBox.Show(this,message,"设置保存失败",MessageBoxButtons.OK,MessageBoxIcon.Warning);
    }

    void Log(string s)=>log.AppendText($"[{DateTime.Now:HH:mm:ss}] {s}{Environment.NewLine}");
    void ChooseInput()
    {
        using var d=new FolderBrowserDialog {
            Description="选择包含 OSGB 数据的文件夹",
            SelectedPath=Directory.Exists(input.Text)?input.Text:
                File.Exists(input.Text)?Path.GetDirectoryName(input.Text)??"":""
        };
        if(d.ShowDialog()==DialogResult.OK) input.Text=d.SelectedPath;
    }
    void ChooseInputFile()
    {
        using var d=new OpenFileDialog {
            Title="选择单个 OSGB 文件",
            Filter="OSGB 文件 (*.osgb)|*.osgb|所有文件 (*.*)|*.*",
            CheckFileExists=true,
            Multiselect=false,
            FileName=File.Exists(input.Text)&&Path.GetExtension(input.Text).Equals(".osgb",StringComparison.OrdinalIgnoreCase)
                ?input.Text:""
        };
        if(d.ShowDialog()==DialogResult.OK) input.Text=d.FileName;
    }
    void ChooseLandCoverImage()
    {
        using var d=new OpenFileDialog{Filter="GeoTIFF 影像 (*.tif;*.tiff)|*.tif;*.tiff|All files (*.*)|*.*"};
        if(d.ShowDialog()==DialogResult.OK) {
            string previous=landCoverImage.Text.Trim();
            if((manualRegions.Count>0||manualCrestLines.Count>0)&&!SamePath(previous,d.FileName)) {
                ClearManualRegions();
                Log("影像已更换，旧手动区域已清除，请重新圈选。");
            }
            landCoverImage.Text=d.FileName;
        }
    }
    static bool SamePath(string first,string second)
    {
        if(string.IsNullOrWhiteSpace(first)||string.IsNullOrWhiteSpace(second)) return false;
        return string.Equals(Path.GetFullPath(first),Path.GetFullPath(second),StringComparison.OrdinalIgnoreCase);
    }
    void ClearManualRegions()
    {
        manualRegions.Clear();
        manualCrestLines.Clear();
        manualRegionsImagePath=null;
        manualRegionStatus.Text="未设置（使用自动分类）";
        ScheduleSettingsSave();
    }
    async Task EditManualRegions()
    {
        string imagePath=landCoverImage.Text.Trim();
        if(!File.Exists(imagePath)) {
            MessageBox.Show("请先选择有效的筛选影像 GeoTIFF。");
            return;
        }
        string? enginePath=ResolveEnginePath();
        if(enginePath==null) {
            MessageBox.Show("找不到解析器。手动圈选需要使用新版 osgb2cass_engine.exe 生成影像预览。");
            return;
        }
        string temporaryDirectory=Path.Combine(Path.GetTempPath(),"osgb2cass_preview_"+Guid.NewGuid().ToString("N"));
        SelectionPreviewSource? previewSource=null;
        editManualRegions.Enabled=false;
        clearManualRegions.Enabled=false;
        run.Enabled=false;
        try {
            previewSource=await LoadSelectionPreview(enginePath,imagePath,temporaryDirectory);
            using var selector=new ManualAreaSelectionForm(
                previewSource,manualRegions,manualCrestLines,shapeLineDisplayWidth,imagePath,enginePath);
            previewSource=null;
            selector.ShapeLineWidthChanged+=width=> {
                shapeLineDisplayWidth=width;
                ScheduleSettingsSave();
            };
            if(selector.ShowDialog(this)==DialogResult.OK) {
                manualRegions.Clear();
                manualRegions.AddRange(selector.SelectedRegions.Select(region=>new List<PointF>(region)));
                manualCrestLines.Clear();
                manualCrestLines.AddRange(selector.SelectedCrestLines.Select(line=>new List<PointF>(line)));
                manualRegionsImagePath=Path.GetFullPath(imagePath);
                manualRegionStatus.Text=$"范围 {manualRegions.Count} 个，坎线 {manualCrestLines.Count} 条";
                Log($"已设置 {manualRegions.Count} 个手动保留区域、{manualCrestLines.Count} 条坎顶线。");
                shapeLineDisplayWidth=selector.SelectedShapeLineWidth;
                ScheduleSettingsSave();
            }
        } catch(Exception ex) {
            Log("手动圈选失败："+ex.Message);
            MessageBox.Show(ex.ToString(),"影像预览失败");
        } finally {
            previewSource?.Dispose();
            try {
                if(Directory.Exists(temporaryDirectory)) Directory.Delete(temporaryDirectory,true);
            } catch(IOException) { } catch(UnauthorizedAccessException) { }
            editManualRegions.Enabled=true;
            clearManualRegions.Enabled=true;
            run.Enabled=true;
        }
    }
    const long MaximumMaterializedPreviewPixels=160_000_000L;
    static bool IsDirectPreviewPixelFormat(PixelFormat format)=>format is
        PixelFormat.Format24bppRgb or PixelFormat.Format32bppArgb or
        PixelFormat.Format32bppRgb or PixelFormat.Format32bppPArgb;
    static async Task<SelectionPreviewSource> LoadSelectionPreview(
        string parserPath,string imagePath,string temporaryDirectory)
    {
        (int Width,int Height,int Bands) info=await GetImageInfo(parserPath,imagePath);
        bool canMaterialize=(long)info.Width*info.Height<=MaximumMaterializedPreviewPixels&&
                            info.Width<=65535&&info.Height<=65535;
        if(canMaterialize&&info.Bands>=3) {
            try {
                var direct=new Bitmap(imagePath);
                if(IsDirectPreviewPixelFormat(direct.PixelFormat)&&
                   direct.Width==info.Width&&direct.Height==info.Height)
                    return new BitmapPreviewSource(direct);
                direct.Dispose();
            } catch(Exception ex) when(ex is ArgumentException or OutOfMemoryException or IOException or
                NotSupportedException or System.Runtime.InteropServices.ExternalException) { }
        }
        Exception? fallbackFailure=null;
        if(canMaterialize) {
            try {
                Directory.CreateDirectory(temporaryDirectory);
                string previewPath=Path.Combine(temporaryDirectory,"preview.bmp");
                await CreateGeoTiffPreview(parserPath,imagePath,previewPath,info.Width,info.Height);
                return new BitmapPreviewSource(new Bitmap(previewPath));
            } catch(Exception ex) when(ex is InvalidOperationException or ArgumentException or
                IOException or NotSupportedException or OutOfMemoryException or
                System.Runtime.InteropServices.ExternalException) {
                fallbackFailure=ex;
            }
        }
        try {
            Directory.CreateDirectory(temporaryDirectory);
            return new VirtualPreviewSource(
                parserPath,imagePath,Path.Combine(temporaryDirectory,"tiles"));
        } catch(Exception ex) when(fallbackFailure!=null) {
            throw new InvalidOperationException(
                fallbackFailure.Message+Environment.NewLine+"按需分块预览也无法启动："+ex.Message,ex);
        }
    }
    static string DescribeNativeExitCode(int exitCode)
    {
        string? reason=unchecked((uint)exitCode) switch {
            0xC0000005u=>"程序访问冲突，通常是 VC++ 运行库版本不匹配或文件损坏",
            0xC0000135u=>"缺少依赖的运行库 DLL",
            0xC0000139u=>"运行库版本不匹配（找不到入口点）",
            _=>null
        };
        return reason==null?"":
            $"可能原因：{reason}。请确认安装目录完整并重新安装最新安装包；该安装包已自带所需的 VC++ 运行库，无需单独安装。"+Environment.NewLine;
    }
    static async Task<(int Width,int Height,int Bands)> GetImageInfo(string parserPath,string imagePath)
    {
        var psi=new ProcessStartInfo(parserPath) {
            UseShellExecute=false,RedirectStandardError=true,RedirectStandardOutput=true,CreateNoWindow=true,
            WorkingDirectory=Path.GetDirectoryName(Path.GetFullPath(parserPath))!
        };
        psi.ArgumentList.Add("--image-info");
        psi.ArgumentList.Add(imagePath);
        using var process=Process.Start(psi) ?? throw new InvalidOperationException("无法启动影像信息读取程序。");
        Task<string> stderrTask=process.StandardError.ReadToEndAsync();
        Task<string> stdoutTask=process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        string stdout=await stdoutTask;
        string stderr=await stderrTask;
        if(process.ExitCode!=0)
            throw new InvalidOperationException(
                $"影像信息读取失败，退出码 {process.ExitCode}。{Environment.NewLine}"+
                DescribeNativeExitCode(process.ExitCode)+stderr+stdout);
        foreach(string line in stdout.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)) {
            string[] parts=line.Split(',');
            if(parts.Length==4&&parts[0]=="IMAGE_INFO"&&
               int.TryParse(parts[1],NumberStyles.Integer,CultureInfo.InvariantCulture,out int width)&&
               int.TryParse(parts[2],NumberStyles.Integer,CultureInfo.InvariantCulture,out int height)&&
               int.TryParse(parts[3],NumberStyles.Integer,CultureInfo.InvariantCulture,out int bands)&&
               width>0&&height>0&&bands>0)
                return (width,height,bands);
        }
        throw new InvalidOperationException($"影像信息读取程序未返回有效结果。{Environment.NewLine}{stdout}{stderr}".TrimEnd());
    }
    static async Task CreateGeoTiffPreview(string parserPath,string imagePath,string previewPath,
                                           int maxWidth,int maxHeight)
    {
        var psi=new ProcessStartInfo(parserPath) {
            UseShellExecute=false,RedirectStandardError=true,RedirectStandardOutput=true,CreateNoWindow=true
        };
        psi.ArgumentList.Add("--preview");
        psi.ArgumentList.Add(imagePath);
        psi.ArgumentList.Add(previewPath);
        psi.ArgumentList.Add(maxWidth.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add(maxHeight.ToString(CultureInfo.InvariantCulture));
        psi.WorkingDirectory=Path.GetDirectoryName(Path.GetFullPath(parserPath))!;
        using var process=Process.Start(psi) ?? throw new InvalidOperationException("无法启动影像预览程序。");
        Task<string> stderrTask=process.StandardError.ReadToEndAsync();
        Task<string> stdoutTask=process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        await Task.WhenAll(stderrTask,stdoutTask);
        string diagnostics=string.Join(Environment.NewLine,
            new[]{await stderrTask,await stdoutTask}.Where(s=>!string.IsNullOrWhiteSpace(s)));
        if(process.ExitCode!=0)
            throw new InvalidOperationException(
                $"影像预览失败，退出码 {process.ExitCode}。{Environment.NewLine}"+
                DescribeNativeExitCode(process.ExitCode)+diagnostics);
        if(!File.Exists(previewPath))
            throw new InvalidOperationException("影像预览程序未生成预览图。");
    }
    void ChooseOutput()
    {
        string extension=GetOutputExtension();
        using var d=new SaveFileDialog {
            Filter="DXF 文件 (*.dxf)|*.dxf|DWG 文件 (*.dwg)|*.dwg",
            FilterIndex=outputFormat.SelectedIndex+1,
            DefaultExt=extension.TrimStart('.'),
            AddExtension=true,
            FileName=Path.GetFileName(output.Text)
        };
        if(d.ShowDialog()==DialogResult.OK) {
            outputFormat.SelectedIndex=d.FilterIndex-1;
            output.Text=Path.ChangeExtension(d.FileName,GetOutputExtension());
        }
    }
    void ChooseEngine()
    {
        using var d=new OpenFileDialog {
            Filter="OSG 解析器 (osgb2cass_engine.exe)|osgb2cass_engine.exe|应用程序 (*.exe)|*.exe",
            FileName="osgb2cass_engine.exe",
            InitialDirectory=File.Exists(engine.Text)?Path.GetDirectoryName(Path.GetFullPath(engine.Text)):""
        };
        if(d.ShowDialog()==DialogResult.OK) {
            engine.Text=Path.GetFullPath(d.FileName);
            RememberEnginePath(engine.Text);
        }
    }
    static string EnginePreferencePath=>Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OSGB2CASS","osgb2cass_engine.path");
    string? FindDefaultEnginePath()
    {
        try {
            string preferencePath=EnginePreferencePath;
            if(File.Exists(preferencePath)) {
                string remembered=File.ReadAllText(preferencePath).Trim();
                if(File.Exists(remembered)) return Path.GetFullPath(remembered);
            }
        } catch(IOException ex) {
            Log("读取已保存的解析器路径失败："+ex.Message);
        } catch(UnauthorizedAccessException ex) {
            Log("读取已保存的解析器路径失败："+ex.Message);
        }

        const string executable="osgb2cass_engine.exe";
        var candidates=new List<string>();
        var visitedDirectories=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddDirectory(string directory)
        {
            if(!visitedDirectories.Add(directory)) return;
            candidates.Add(Path.Combine(directory,executable));
            candidates.Add(Path.Combine(directory,"native","build","Release",executable));
            candidates.Add(Path.Combine(directory,"native","build","Debug",executable));
            candidates.Add(Path.Combine(directory,"OSGB2CASS.WinForms","bin","Release","net10.0-windows",executable));
            candidates.Add(Path.Combine(directory,"OSGB2CASS.WinForms","bin","Debug","net10.0-windows",executable));
        }
        foreach(string startDirectory in new[]{AppContext.BaseDirectory,Environment.CurrentDirectory}) {
            DirectoryInfo? directory=new(startDirectory);
            for(int depth=0;directory!=null&&depth<8;depth++,directory=directory.Parent)
                AddDirectory(directory.FullName);
        }
        foreach(string directory in (Environment.GetEnvironmentVariable("PATH") ?? "")
                    .Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(directory,executable));
        return candidates.FirstOrDefault(File.Exists) is string found
            ?Path.GetFullPath(found):null;
    }
    void RememberEnginePath(string path)
    {
        try {
            string preferencePath=EnginePreferencePath;
            Directory.CreateDirectory(Path.GetDirectoryName(preferencePath)!);
            File.WriteAllText(preferencePath,Path.GetFullPath(path),new UTF8Encoding(false));
        } catch(IOException ex) {
            Log("保存解析器路径失败："+ex.Message);
        } catch(UnauthorizedAccessException ex) {
            Log("保存解析器路径失败："+ex.Message);
        }
    }
    string? ResolveEnginePath()
    {
        string configured=engine.Text.Trim();
        if(File.Exists(configured)) return Path.GetFullPath(configured);
        string? discovered=FindDefaultEnginePath();
        if(discovered!=null) engine.Text=discovered;
        return discovered;
    }
    void ChooseDwgConverter()
    {
        using var d=new OpenFileDialog{Filter="ODA File Converter (ODAFileConverter.exe)|ODAFileConverter.exe|应用程序 (*.exe)|*.exe"};
        if(d.ShowDialog()==DialogResult.OK) dwgConverter.Text=d.FileName;
    }
    string GetOutputExtension()=>outputFormat.SelectedIndex==1?".dwg":".dxf";
    void UpdateOutputExtension()
    {
        if(!string.IsNullOrWhiteSpace(output.Text))
            output.Text=Path.ChangeExtension(output.Text,GetOutputExtension());
    }
    static string? FindOdaFileConverter()
    {
        const string executable="ODAFileConverter.exe";
        string bundledCandidate=Path.Combine(AppContext.BaseDirectory,"ODAFileConverter",executable);
        if(File.Exists(bundledCandidate)) return bundledCandidate;
        foreach(string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries)) {
            string candidate=Path.Combine(directory,executable);
            if(File.Exists(candidate)) return candidate;
        }
        foreach(string programFiles in new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                                             Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)}) {
            if(string.IsNullOrWhiteSpace(programFiles)) continue;
            string odaDirectory=Path.Combine(programFiles,"ODA");
            if(!Directory.Exists(odaDirectory)) continue;
            string directCandidate=Path.Combine(odaDirectory,executable);
            if(File.Exists(directCandidate)) return directCandidate;
            foreach(string versionDirectory in Directory.EnumerateDirectories(odaDirectory)) {
                string candidate=Path.Combine(versionDirectory,executable);
                if(File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }
    static string? FindDefaultLandCoverImage()
    {
        const string imageName="1029元山村算量1.tif";
        string[] candidates={
            Path.Combine(AppContext.BaseDirectory,"resources",imageName),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","resources",imageName)),
            Path.Combine(Environment.CurrentDirectory,"resources",imageName)
        };
        return candidates.FirstOrDefault(File.Exists);
    }
    async Task RunPipeline()
    {
        string? enginePath=ResolveEnginePath();
        if(enginePath==null){MessageBox.Show("找不到 osgb2cass_engine.exe。请先按 README 编译 native 工程，或手动选择一次解析器路径。");return;}
        string source=input.Text.Trim();
        bool sourceIsDirectory=Directory.Exists(source);
        bool sourceIsOsgbFile=File.Exists(source)&&Path.GetExtension(source).Equals(".osgb",StringComparison.OrdinalIgnoreCase);
        if(!sourceIsDirectory&&!sourceIsOsgbFile) {
            MessageBox.Show("请选择包含 OSGB 数据的文件夹，或选择一个 .osgb 文件。");
            return;
        }
        string imagePath=landCoverImage.Text.Trim();
        if(!string.IsNullOrEmpty(imagePath)&&!File.Exists(imagePath)) {
            MessageBox.Show("找不到筛选影像文件，请重新选择 GeoTIFF，或清空此栏以关闭影像筛选。");
            return;
        }
        if((manualRegions.Count>0||manualCrestLines.Count>0)&&string.IsNullOrEmpty(imagePath)) {
            MessageBox.Show("手动保留范围需要对应的筛选影像，请重新选择影像并圈选，或清除手动范围。");
            return;
        }
        if(manualCrestLines.Count>0&&manualRegions.Count==0) {
            MessageBox.Show("坎顶线必须绘制在至少一个手动取点范围内。");
            return;
        }
        if((manualRegions.Count>0||manualCrestLines.Count>0)&&!SamePath(imagePath,manualRegionsImagePath ?? "")) {
            MessageBox.Show("筛选影像已变化，手动范围与影像不匹配。请重新圈选或清除手动范围。");
            return;
        }
        if(string.IsNullOrWhiteSpace(output.Text)){MessageBox.Show("请设置输出文件路径。");return;}
        bool writeDwg=outputFormat.SelectedIndex==1;
        string outputExtension=GetOutputExtension();
        double denseSpacing=(double)spacing.Value;
        double elevationThreshold=(double)heightDifferenceThreshold.Value;
        double outlierThreshold=(double)outlierDifferenceThreshold.Value;
        double growthFactor=(double)spacingGrowthFactor.Value;
        double maxSpacing=(double)maximumSpacing.Value;
        double pointSpacing=(double)minimumPointSpacing.Value;
        double highDifferencePointSpacing=(double)highDifferenceMinimumSpacing.Value;
        double crestLineInterval=(double)crestLineSpacing.Value;
        double crestPerpendicularDistance=(double)crestPerpendicularMaxDistance.Value;
        bool chooseFarthestToe=crestToeSelection.SelectedIndex==1;
        double boundaryMappingDistance=(double)polygonBoundaryMappingDistance.Value;
        bool placeOuterPointsOnPolygon=polygonBoundaryPointSelection.SelectedIndex==1;
        string dwgVersionCode="";
        if(writeDwg) {
            if(dwgVersion.SelectedItem is not DwgVersionOption selectedVersion) {
                MessageBox.Show("请选择有效的 DWG 版本。");
                return;
            }
            dwgVersionCode=selectedVersion.Code;
        }
        if(!string.Equals(Path.GetExtension(output.Text),outputExtension,StringComparison.OrdinalIgnoreCase)) {
            MessageBox.Show($"所选格式为 {outputExtension}，请使用相同扩展名的输出路径。");
            return;
        }
        string converterPath=dwgConverter.Text.Trim();
        if(writeDwg&&!File.Exists(converterPath))
            converterPath=FindOdaFileConverter() ?? "";
        if(writeDwg&&!File.Exists(converterPath)) {
            MessageBox.Show("生成 DWG 需要 ODA File Converter。请安装后在“DWG 转换器”一栏选择 ODAFileConverter.exe。");
            return;
        }
        run.Enabled=false; progress.Visible=true;
        string? csv=null;
        string? temporaryDxf=null;
        string? manualRegionsFile=null;
        string? manualCrestLinesFile=null;
        string? crestStationsFile=null;
        try {
            string csvPath=Path.Combine(Path.GetTempPath(),"osgb2cass_"+Guid.NewGuid().ToString("N")+".csv");
            csv=csvPath;
            if(manualRegions.Count>0) {
                manualRegionsFile=Path.Combine(Path.GetTempPath(),"osgb2cass_regions_"+Guid.NewGuid().ToString("N")+".csv");
                WriteManualRegions(manualRegionsFile,manualRegions);
            }
            if(manualCrestLines.Count>0) {
                manualCrestLinesFile=Path.Combine(Path.GetTempPath(),"osgb2cass_crest_lines_"+Guid.NewGuid().ToString("N")+".csv");
                crestStationsFile=Path.Combine(Path.GetTempPath(),"osgb2cass_crest_stations_"+Guid.NewGuid().ToString("N")+".csv");
                WriteManualCrestLines(manualCrestLinesFile,manualCrestLines);
            }
            Log(string.IsNullOrEmpty(imagePath)
                ?"启动 OSG 原生解析器，读取 L0-L24 层级并按需逐级补缺..."
                :manualCrestLines.Count>0
                    ?$"启动 OSG 原生解析器，按手动范围筛选并为 {manualCrestLines.Count} 条坎顶线按 {crestLineInterval:F2} 米间距优先取点..."
                    :manualRegions.Count>0
                    ?$"启动 OSG 原生解析器，按手动圈选的 {manualRegions.Count} 个区域保留点（画区内绕过颜色分类）..."
                    :"启动 OSG 原生解析器，并按 GeoTIFF 影像自动排除透明区、树林和明显彩色屋顶...");
            var psi=new ProcessStartInfo(enginePath) {
                UseShellExecute=false,RedirectStandardError=true,RedirectStandardOutput=true,CreateNoWindow=true
            };
            psi.WorkingDirectory=Path.GetDirectoryName(enginePath)!;
            psi.ArgumentList.Add(source);
            psi.ArgumentList.Add(csvPath);
            if(!string.IsNullOrEmpty(imagePath)) {
                psi.ArgumentList.Add(imagePath);
                if(manualRegionsFile!=null) psi.ArgumentList.Add(manualRegionsFile);
                if(manualCrestLinesFile!=null) {
                    psi.ArgumentList.Add(manualCrestLinesFile);
                    psi.ArgumentList.Add(crestLineInterval.ToString("R",CultureInfo.InvariantCulture));
                    psi.ArgumentList.Add(crestStationsFile!);
                }
            }
            using var proc=Process.Start(psi) ?? throw new Exception("无法启动解析器");
            Task<string> stderrTask=proc.StandardError.ReadToEndAsync();
            Task<string> stdoutTask=proc.StandardOutput.ReadToEndAsync();
            await proc.WaitForExitAsync();
            await Task.WhenAll(stderrTask,stdoutTask);
            string stderr=await stderrTask;
            string stdout=await stdoutTask;
            foreach(var line in stderr.Split(Environment.NewLine,StringSplitOptions.RemoveEmptyEntries)) Log(line);
            bool partialRead=stderr.Contains("READ_FAILED,",StringComparison.Ordinal);
            if(proc.ExitCode!=0) {
                string diagnostics=string.Join(Environment.NewLine,new[]{stderr,stdout}.Where(s=>!string.IsNullOrWhiteSpace(s)));
                string failure=diagnostics.Contains("CREST_LINE_ERROR",StringComparison.Ordinal)?"坎顶线处理失败":
                    proc.ExitCode==6?"坐标元数据读取失败":
                    proc.ExitCode==7?"影像筛选失败":"OSG 解析失败";
                throw new Exception($"{failure}，退出码 {proc.ExitCode}。{Environment.NewLine}{diagnostics}");
            }
            if(partialRead) Log("警告：部分 OSGB 文件读取失败，正在使用其余可读层级继续处理；请检查缺失区域。");
            Log($"正在按地形起伏自适应采样并写入 {outputExtension.ToUpperInvariant()}...");
            Log($"采样参数：密集间距 {denseSpacing:F2} 米，边界高差阈值 {elevationThreshold:F2} 米，孤立高差阈值 {outlierThreshold:F2} 米，间距倍率 {growthFactor:F2}，最大间距 {maxSpacing:F2} 米，普通最小点间距 {pointSpacing:F2} 米，高差边界最小间距 {highDifferencePointSpacing:F2} 米，坎线采样间距 {crestLineInterval:F2} 米，垂线最大搜索距离 {crestPerpendicularDistance:F2} 米，坎底选择方式 {(chooseFarthestToe?"最远局部低点":"最近局部低点")}，范围边界多映射距离 {boundaryMappingDistance:F2} 米，最外沿点方式 {(placeOuterPointsOnPolygon?"优先落在多边形边界":"当前方式")}。");
            long result;
            if(writeDwg) {
                string dxfPath=Path.Combine(Path.GetTempPath(),"osgb2cass_"+Guid.NewGuid().ToString("N")+".dxf");
                temporaryDxf=dxfPath;
                result=await Task.Run(()=>CreateDxf(csvPath,dxfPath,denseSpacing,elevationThreshold,outlierThreshold,maxSpacing,growthFactor,pointSpacing,highDifferencePointSpacing,crestStationsFile,crestLineInterval,crestPerpendicularDistance,chooseFarthestToe,boundaryMappingDistance,manualRegions.Count>0,placeOuterPointsOnPolygon));
                Log($"调用 ODA File Converter 输出 {dwgVersionCode} DWG...");
                await ConvertDxfToDwg(dxfPath,output.Text,converterPath,dwgVersionCode);
            } else {
                result=await Task.Run(()=>CreateDxf(csvPath,output.Text,denseSpacing,elevationThreshold,outlierThreshold,maxSpacing,growthFactor,pointSpacing,highDifferencePointSpacing,crestStationsFile,crestLineInterval,crestPerpendicularDistance,chooseFarthestToe,boundaryMappingDistance,manualRegions.Count>0,placeOuterPointsOnPolygon));
            }
            Log($"完成：{result:N0} 个点。{outputExtension.ToUpperInvariant()}：{output.Text}");
            string completion=partialRead
                ? $"生成完成：{result:N0} 个点。部分 OSGB 未能读取，结果可能有缺失，请检查日志。"
                : $"生成完成：{result:N0} 个点。";
            MessageBox.Show(completion,"OSGB2CASS");
        } catch(Exception ex) { Log("错误："+ex.Message); MessageBox.Show(ex.ToString(),"处理失败"); }
        finally {
            if(csv!=null&&File.Exists(csv)) File.Delete(csv);
            if(temporaryDxf!=null&&File.Exists(temporaryDxf)) File.Delete(temporaryDxf);
            if(manualRegionsFile!=null&&File.Exists(manualRegionsFile)) File.Delete(manualRegionsFile);
            if(manualCrestLinesFile!=null&&File.Exists(manualCrestLinesFile)) File.Delete(manualCrestLinesFile);
            if(crestStationsFile!=null&&File.Exists(crestStationsFile)) File.Delete(crestStationsFile);
            progress.Visible=false; run.Enabled=true;
        }
    }
    static void WriteManualRegions(string path,IReadOnlyList<List<PointF>> regions)
    {
        var lines=new List<string>{"polygon,u,v"};
        for(int polygon=0;polygon<regions.Count;polygon++)
            foreach(PointF point in regions[polygon])
                lines.Add(string.Join(",",polygon.ToString(CultureInfo.InvariantCulture),
                    point.X.ToString("R",CultureInfo.InvariantCulture),
                    point.Y.ToString("R",CultureInfo.InvariantCulture)));
        File.WriteAllLines(path,lines,new UTF8Encoding(false));
    }
    static void WriteManualCrestLines(string path,IReadOnlyList<List<PointF>> crestLines)
    {
        var lines=new List<string>{"line,u,v"};
        for(int line=0;line<crestLines.Count;line++)
            foreach(PointF point in crestLines[line])
                lines.Add(string.Join(",",line.ToString(CultureInfo.InvariantCulture),
                    point.X.ToString("R",CultureInfo.InvariantCulture),
                    point.Y.ToString("R",CultureInfo.InvariantCulture)));
        File.WriteAllLines(path,lines,new UTF8Encoding(false));
    }
    static async Task ConvertDxfToDwg(string dxfPath,string dwgPath,string converterPath,string version)
    {
        string workDirectory=Path.Combine(Path.GetTempPath(),"osgb2cass_dwg_"+Guid.NewGuid().ToString("N"));
        string inputDirectory=Path.Combine(workDirectory,"input");
        string convertedDirectory=Path.Combine(workDirectory,"converted");
        string inputDxf=Path.Combine(inputDirectory,Path.GetFileName(dxfPath));
        string stagedOutput=Path.GetFullPath(dwgPath)+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            Directory.CreateDirectory(inputDirectory);
            Directory.CreateDirectory(convertedDirectory);
            File.Copy(dxfPath,inputDxf);
            var startInfo=new ProcessStartInfo(converterPath) {
                UseShellExecute=false,
                RedirectStandardError=true,
                RedirectStandardOutput=true,
                CreateNoWindow=true
            };
            startInfo.ArgumentList.Add(inputDirectory);
            startInfo.ArgumentList.Add(convertedDirectory);
            startInfo.ArgumentList.Add(version);
            startInfo.ArgumentList.Add("DWG");
            startInfo.ArgumentList.Add("0");
            startInfo.ArgumentList.Add("0");
            startInfo.ArgumentList.Add(Path.GetFileName(inputDxf));
            using var process=Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动 ODA File Converter。");
            Task<string> stderrTask=process.StandardError.ReadToEndAsync();
            Task<string> stdoutTask=process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            await Task.WhenAll(stderrTask,stdoutTask);
            string diagnostics=string.Join(Environment.NewLine,new[]{await stderrTask,await stdoutTask}.Where(s=>!string.IsNullOrWhiteSpace(s)));
            if(process.ExitCode!=0)
                throw new InvalidOperationException($"ODA File Converter 转换失败，退出码 {process.ExitCode}。{Environment.NewLine}{diagnostics}");
            string convertedDwg=Path.Combine(convertedDirectory,Path.GetFileNameWithoutExtension(inputDxf)+".dwg");
            if(!File.Exists(convertedDwg))
                throw new InvalidOperationException($"ODA File Converter 未生成预期的 DWG 文件。{Environment.NewLine}{diagnostics}");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dwgPath))!);
            File.Copy(convertedDwg,stagedOutput);
            File.Move(stagedOutput,Path.GetFullPath(dwgPath),true);
        } finally {
            if(File.Exists(stagedOutput)) File.Delete(stagedOutput);
            if(Directory.Exists(workDirectory)) Directory.Delete(workDirectory,true);
        }
    }
    public sealed class PersistedSettings
    {
        public int Version { get; set; }=1;
        public string? InputFolder { get; set; }
        public string? LandCoverImage { get; set; }
        public string? OutputPath { get; set; }
        public string? EnginePath { get; set; }
        public string? DwgConverterPath { get; set; }
        public int? OutputFormatIndex { get; set; }
        public int? CrestToeSelectionIndex { get; set; }
        public int? PolygonBoundaryPointSelectionIndex { get; set; }
        public string? DwgVersionCode { get; set; }
        public decimal? DenseSpacing { get; set; }
        public decimal? HeightDifferenceThreshold { get; set; }
        public decimal? OutlierDifferenceThreshold { get; set; }
        public decimal? SpacingGrowthFactor { get; set; }
        public decimal? MaximumSpacing { get; set; }
        public decimal? MinimumPointSpacing { get; set; }
        public decimal? HighDifferenceMinimumSpacing { get; set; }
        public decimal? CrestLineSpacing { get; set; }
        public decimal? CrestPerpendicularMaxDistance { get; set; }
        public decimal? PolygonBoundaryMappingDistance { get; set; }
        public decimal? ShapeLineDisplayWidth { get; set; }
        public decimal? CrestLineDisplayWidth { get; set; }
        public string? ManualRegionsImagePath { get; set; }
        public List<List<SavedPoint>>? ManualRegions { get; set; }
        public List<List<SavedPoint>>? ManualCrestLines { get; set; }
    }

    public sealed class SavedPoint
    {
        public float X { get; set; }
        public float Y { get; set; }
    }

    sealed record DwgVersionOption(string Label,string Code);
    readonly record struct TerrainPoint(double X,double Y,double Z,int Lod,int SourceId,
                                        bool IsPolygonBoundary,double BoundaryDistance=-1,
                                        double BoundaryX=double.NaN,double BoundaryY=double.NaN);
    readonly record struct TerrainPointPair(TerrainPoint First,TerrainPoint Second);
    readonly record struct CrestProfilePoint(double Distance,double AlongDistance,TerrainPoint Point);
    readonly record struct CrestStation(int Line,int Index,double X,double Y,double TangentX,double TangentY);
    enum CrestFeature { LeftCrest,LeftToe,RightCrest,RightToe }
    readonly record struct CrestSectionPoint(TerrainPoint Point,CrestFeature Feature,double AlongDistance);
    readonly record struct CrestSample(TerrainPoint Point,int Line,int Station,CrestFeature Feature);
    readonly record struct SampleCandidate(TerrainPoint Point,double Spacing,CrestSample? Crest,
                                           bool IsPolygonBoundaryAnchor=false);

    sealed class CrestSection
    {
        readonly SortedDictionary<int,CrestProfilePoint> leftProfile=new();
        readonly SortedDictionary<int,CrestProfilePoint> rightProfile=new();

        public void Add(TerrainPoint point,bool isLeft,double distance,double alongDistance,double denseSpacing)
        {
            SortedDictionary<int,CrestProfilePoint> profile=isLeft?leftProfile:rightProfile;
            int distanceBin=(int)Math.Floor(distance/denseSpacing);
            if(!profile.TryGetValue(distanceBin,out CrestProfilePoint existing)||
               Math.Abs(alongDistance)<Math.Abs(existing.AlongDistance)||
               (Math.Abs(alongDistance)==Math.Abs(existing.AlongDistance)&&
                (point.Z>existing.Point.Z||(point.Z==existing.Point.Z&&point.Lod>existing.Point.Lod))))
                profile[distanceBin]=new CrestProfilePoint(distance,alongDistance,point);
        }

        static CrestProfilePoint? FindHighest(SortedDictionary<int,CrestProfilePoint> profile)
        {
            CrestProfilePoint? highest=null;
            foreach(CrestProfilePoint candidate in profile.Values)
                if(!highest.HasValue||candidate.Point.Z>highest.Value.Point.Z||
                   (candidate.Point.Z==highest.Value.Point.Z&&candidate.Point.Lod>highest.Value.Point.Lod))
                    highest=candidate;
            return highest;
        }

        static CrestProfilePoint? FindSlopeToe(
            SortedDictionary<int,CrestProfilePoint> profile,double denseSpacing,
            double elevationThreshold,bool chooseFarthest)
        {
            CrestProfilePoint[] samples=profile.Values.ToArray();
            double minimumSlope=elevationThreshold/denseSpacing;
            CrestProfilePoint? selected=null;
            for(int i=1;i<samples.Length-1;i++) {
                CrestProfilePoint inner=samples[i-1];
                CrestProfilePoint current=samples[i];
                CrestProfilePoint outer=samples[i+1];
                double innerDistance=current.Distance-inner.Distance;
                double outerDistance=outer.Distance-current.Distance;
                if(innerDistance<=1e-9||outerDistance<=1e-9) continue;
                double inwardSlope=(current.Point.Z-inner.Point.Z)/innerDistance;
                double outwardSlope=(outer.Point.Z-current.Point.Z)/outerDistance;
                if(inwardSlope < -minimumSlope&&outwardSlope>=-minimumSlope) {
                    if(!chooseFarthest) return current;
                    selected=current;
                }
            }
            return selected;
        }

        public IEnumerable<CrestSectionPoint> Points(double denseSpacing,double elevationThreshold,
                                                       bool chooseFarthestToe)
        {
            CrestProfilePoint? leftHighest=FindHighest(leftProfile);
            if(leftHighest.HasValue)
                yield return new CrestSectionPoint(leftHighest.Value.Point,CrestFeature.LeftCrest,
                    leftHighest.Value.AlongDistance);
            CrestProfilePoint? leftToe=FindSlopeToe(leftProfile,denseSpacing,elevationThreshold,chooseFarthestToe);
            if(leftToe.HasValue)
                yield return new CrestSectionPoint(leftToe.Value.Point,CrestFeature.LeftToe,
                    leftToe.Value.AlongDistance);
            CrestProfilePoint? rightHighest=FindHighest(rightProfile);
            if(rightHighest.HasValue)
                yield return new CrestSectionPoint(rightHighest.Value.Point,CrestFeature.RightCrest,
                    rightHighest.Value.AlongDistance);
            CrestProfilePoint? rightToe=FindSlopeToe(rightProfile,denseSpacing,elevationThreshold,chooseFarthestToe);
            if(rightToe.HasValue)
                yield return new CrestSectionPoint(rightToe.Value.Point,CrestFeature.RightToe,
                    rightToe.Value.AlongDistance);
        }
    }

    sealed class TerrainCell
    {
        public double MinZ=double.PositiveInfinity;
        public double MaxZ=double.NegativeInfinity;
        public TerrainPoint Best;
        public TerrainPoint Highest;
        public TerrainPoint BoundaryBest;
        public TerrainPoint InteriorHighest;
        bool hasPoint;
        bool hasBoundaryPoint;
        bool hasInteriorPoint;
        public TerrainPoint PolygonMappingPoint=>
            hasBoundaryPoint?BoundaryBest:hasInteriorPoint?InteriorHighest:Best;
        public TerrainPoint SelectedPoint(bool usePolygonMappingRule)=>
            usePolygonMappingRule?PolygonMappingPoint:Best;

        public void Add(TerrainPoint point)
        {
            MinZ=Math.Min(MinZ,point.Z);
            MaxZ=Math.Max(MaxZ,point.Z);
            if(!hasPoint||point.Z<Best.Z||(point.Z==Best.Z&&point.Lod>Best.Lod))
                Best=point;
            if(!hasPoint||point.Z>Highest.Z||(point.Z==Highest.Z&&point.Lod>Highest.Lod))
                Highest=point;
            hasPoint=true;
            if(point.IsPolygonBoundary) {
                if(!hasBoundaryPoint||point.Z<BoundaryBest.Z||
                   (point.Z==BoundaryBest.Z&&point.Lod>BoundaryBest.Lod))
                    BoundaryBest=point;
                hasBoundaryPoint=true;
            } else {
                if(!hasInteriorPoint||point.Z>InteriorHighest.Z||
                   (point.Z==InteriorHighest.Z&&point.Lod>InteriorHighest.Lod))
                    InteriorHighest=point;
                hasInteriorPoint=true;
            }
        }
    }

    static List<CrestStation> ReadCrestStations(string path)
    {
        var stations=new List<CrestStation>();
        using var reader=new StreamReader(path,Encoding.UTF8);
        if(reader.ReadLine()!="line,station,x,y,tx,ty")
            throw new InvalidDataException("坎线目标点文件表头无效。");
        string? line;
        while((line=reader.ReadLine())!=null) {
            if(string.IsNullOrWhiteSpace(line)) continue;
            string[] values=line.Split(',');
            if(values.Length!=6||
               !int.TryParse(values[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out int lineId)||
               !int.TryParse(values[1],NumberStyles.Integer,CultureInfo.InvariantCulture,out int stationId)||
               !double.TryParse(values[2],NumberStyles.Float,CultureInfo.InvariantCulture,out double x)||
               !double.TryParse(values[3],NumberStyles.Float,CultureInfo.InvariantCulture,out double y)||
               !double.TryParse(values[4],NumberStyles.Float,CultureInfo.InvariantCulture,out double tangentX)||
               !double.TryParse(values[5],NumberStyles.Float,CultureInfo.InvariantCulture,out double tangentY)||
               lineId<0||stationId<0||!double.IsFinite(x)||!double.IsFinite(y)||
               !double.IsFinite(tangentX)||!double.IsFinite(tangentY))
                throw new InvalidDataException("坎线目标点文件格式无效。");
            double tangentLength=Math.Sqrt(tangentX*tangentX+tangentY*tangentY);
            if(!double.IsFinite(tangentLength)||tangentLength<1e-9)
                throw new InvalidDataException("坎线目标点切线方向无效。");
            stations.Add(new CrestStation(lineId,stationId,x,y,
                tangentX/tangentLength,tangentY/tangentLength));
        }
        if(stations.Count==0)
            throw new InvalidDataException("坎线没有生成可用的目标点。");
        return stations;
    }

    static List<TerrainPoint> SelectAdaptiveSamples(string csv,double denseSpacing,
                                                     double elevationThreshold,double outlierThreshold,
                                                     double maxSpacing,
                                                     double growthFactor,double minPointSpacing,
                                                     double highDifferenceMinSpacing,
                                                     string? crestStationsCsv,double crestLineSpacing,
                                                     double crestPerpendicularMaxDistance,
                                                     bool chooseFarthestToe,
                                                     double polygonBoundaryMappingDistance,
                                                     bool hasManualRegions,
                                                     bool placeOuterPointsOnPolygon)
    {
        if(!double.IsFinite(polygonBoundaryMappingDistance)||polygonBoundaryMappingDistance<0)
            throw new ArgumentOutOfRangeException(nameof(polygonBoundaryMappingDistance));
        List<CrestStation> crestStations=string.IsNullOrWhiteSpace(crestStationsCsv)
            ?new List<CrestStation>():ReadCrestStations(crestStationsCsv);
        if(crestStations.Count>0&&(!double.IsFinite(crestLineSpacing)||crestLineSpacing<=0))
            throw new ArgumentOutOfRangeException(nameof(crestLineSpacing));
        if(crestStations.Count>0&&(!double.IsFinite(crestPerpendicularMaxDistance)||
                                   crestPerpendicularMaxDistance<=0))
            throw new ArgumentOutOfRangeException(nameof(crestPerpendicularMaxDistance));
        double alongTolerance=crestStations.Count==0?0:crestLineSpacing/2;
        double stationBucketSize=crestStations.Count==0?1:
            Math.Max(alongTolerance,crestPerpendicularMaxDistance);
        double stationSearchRadius=crestStations.Count==0?0:
            Math.Sqrt(alongTolerance*alongTolerance+
                      crestPerpendicularMaxDistance*crestPerpendicularMaxDistance);
        long stationBucketRange=crestStations.Count==0?0:
            (long)Math.Ceiling(stationSearchRadius/stationBucketSize)+1;
        var stationBuckets=new Dictionary<(long X,long Y),List<int>>();
        for(int i=0;i<crestStations.Count;i++) {
            CrestStation station=crestStations[i];
            var stationKey=((long)Math.Floor(station.X/stationBucketSize),
                            (long)Math.Floor(station.Y/stationBucketSize));
            if(!stationBuckets.TryGetValue(stationKey,out var stationIndexes))
                stationBuckets[stationKey]=stationIndexes=new List<int>();
            stationIndexes.Add(i);
        }
        var crestSections=Enumerable.Range(0,crestStations.Count)
            .Select(_=>new CrestSection()).ToArray();
        var cells=new Dictionary<(long X,long Y),TerrainCell>();
        using(var sr=new StreamReader(csv,Encoding.UTF8)) {
            string header=sr.ReadLine()??"";
            string[] columns=header.Split(',');
            bool hasBoundaryDistanceColumn=columns.Contains("boundary_distance",StringComparer.Ordinal);
            int boundaryXColumn=Array.IndexOf(columns,"boundary_x");
            int boundaryYColumn=Array.IndexOf(columns,"boundary_y");
            if(hasManualRegions&&!hasBoundaryDistanceColumn)
                throw new InvalidDataException("当前 OSG 解析器未提供多边形边界距离；请重新编译并选择最新版解析器。");
            if(hasManualRegions&&placeOuterPointsOnPolygon&&(boundaryXColumn<0||boundaryYColumn<0))
                throw new InvalidDataException("当前 OSG 解析器未提供多边形边界投影坐标；请重新编译并选择最新版解析器。");
            string? line;
            while((line=sr.ReadLine())!=null) {
                var p=line.Split(','); if(p.Length<3) continue;
                if(!double.TryParse(p[0],NumberStyles.Float,CultureInfo.InvariantCulture,out double x)||
                   !double.TryParse(p[1],NumberStyles.Float,CultureInfo.InvariantCulture,out double y)||
                   !double.TryParse(p[2],NumberStyles.Float,CultureInfo.InvariantCulture,out double z)) continue;
                if(!double.IsFinite(x)||!double.IsFinite(y)||!double.IsFinite(z)) continue;
                int lod=24;
                if(p.Length>3&&!int.TryParse(p[3],NumberStyles.Integer,CultureInfo.InvariantCulture,out lod)) continue;
                if(lod<0||lod>24) continue;
                int sourceId=0;
                if(p.Length>4&&!int.TryParse(p[4],NumberStyles.Integer,CultureInfo.InvariantCulture,out sourceId)) continue;
                double boundaryDistance=-1;
                if(hasBoundaryDistanceColumn) {
                    if(p.Length<6||
                       !double.TryParse(p[5],NumberStyles.Float,CultureInfo.InvariantCulture,out boundaryDistance)||
                       !double.IsFinite(boundaryDistance)||(boundaryDistance<0&&boundaryDistance!=-1))
                        continue;
                }
                double boundaryX=double.NaN,boundaryY=double.NaN;
                if(boundaryXColumn>=0&&boundaryYColumn>=0) {
                    if(p.Length<=Math.Max(boundaryXColumn,boundaryYColumn)||
                       !double.TryParse(p[boundaryXColumn],NumberStyles.Float,CultureInfo.InvariantCulture,out boundaryX)||
                       !double.TryParse(p[boundaryYColumn],NumberStyles.Float,CultureInfo.InvariantCulture,out boundaryY)||
                       (boundaryDistance>=0&&(!double.IsFinite(boundaryX)||!double.IsFinite(boundaryY))))
                        continue;
                }
                if(hasManualRegions&&boundaryDistance<0)
                    throw new InvalidDataException("解析器未能计算手绘多边形的边界距离，请重新编译并选择最新版解析器。");
                bool isPolygonBoundary=hasManualRegions&&boundaryDistance>=0&&
                    boundaryDistance<=polygonBoundaryMappingDistance;
                var point=new TerrainPoint(x,y,z,lod,sourceId,isPolygonBoundary,
                    boundaryDistance,boundaryX,boundaryY);
                var key=((long)Math.Floor(x/denseSpacing),(long)Math.Floor(y/denseSpacing));
                if(!cells.TryGetValue(key,out var terrainCell)) cells[key]=terrainCell=new TerrainCell();
                terrainCell.Add(point);
                if(crestStations.Count>0) {
                    var stationKey=((long)Math.Floor(x/stationBucketSize),
                                    (long)Math.Floor(y/stationBucketSize));
                    for(long dx=-stationBucketRange;dx<=stationBucketRange;dx++) {
                        for(long dy=-stationBucketRange;dy<=stationBucketRange;dy++) {
                            if(!stationBuckets.TryGetValue((stationKey.Item1+dx,stationKey.Item2+dy),out var stationIndexes))
                                continue;
                            foreach(int stationIndex in stationIndexes) {
                                CrestStation station=crestStations[stationIndex];
                                double differenceX=x-station.X;
                                double differenceY=y-station.Y;
                                double alongDistance=differenceX*station.TangentX+
                                    differenceY*station.TangentY;
                                if(Math.Abs(alongDistance)>alongTolerance) continue;
                                double perpendicularDistance=
                                    -differenceX*station.TangentY+differenceY*station.TangentX;
                                if(Math.Abs(perpendicularDistance)<1e-9||
                                   Math.Abs(perpendicularDistance)>crestPerpendicularMaxDistance)
                                    continue;
                                crestSections[stationIndex].Add(point,perpendicularDistance>0,
                                    Math.Abs(perpendicularDistance),alongDistance,denseSpacing);
                            }
                        }
                    }
                }
            }
        }
        if(cells.Count==0) {
            if(crestStations.Count>0)
                throw new InvalidOperationException("OSGB 数据中没有可用于坎线取点的顶点。");
            return new List<TerrainPoint>();
        }
        if(growthFactor<=1) throw new ArgumentOutOfRangeException(nameof(growthFactor));
        if(maxSpacing<denseSpacing) throw new ArgumentOutOfRangeException(nameof(maxSpacing));
        if(outlierThreshold<=0) throw new ArgumentOutOfRangeException(nameof(outlierThreshold));
        if(minPointSpacing<=0) throw new ArgumentOutOfRangeException(nameof(minPointSpacing));
        if(highDifferenceMinSpacing<=0) throw new ArgumentOutOfRangeException(nameof(highDifferenceMinSpacing));

        var crestPoints=new Dictionary<(double X,double Y),CrestSample>();
        for(int i=0;i<crestSections.Length;i++) {
            CrestStation station=crestStations[i];
            foreach(CrestSectionPoint sectionPoint in crestSections[i].Points(
                        denseSpacing,elevationThreshold,chooseFarthestToe)) {
                TerrainPoint point=sectionPoint.Point with {
                    X=sectionPoint.Point.X-station.TangentX*sectionPoint.AlongDistance,
                    Y=sectionPoint.Point.Y-station.TangentY*sectionPoint.AlongDistance
                };
                var sample=new CrestSample(point,station.Line,station.Index,sectionPoint.Feature);
                var key=(point.X,point.Y);
                if(!crestPoints.TryGetValue(key,out CrestSample existing)||
                   point.Z>existing.Point.Z||
                   (point.Z==existing.Point.Z&&point.Lod>existing.Point.Lod))
                    crestPoints[key]=sample;
            }
        }
        if(crestStations.Count>0&&crestPoints.Count==0)
            throw new InvalidOperationException("坎线垂线搜索范围内没有 OSGB 顶点；请调整坎线或增大垂线最大距离。");

        Dictionary<(long X,long Y),List<TerrainPoint>> denseSamples=
            SelectSupportedDenseSamples(cells,elevationThreshold,outlierThreshold,hasManualRegions);
        var denseCells=new Dictionary<(long X,long Y),TerrainCell>();
        foreach(var entry in denseSamples) {
            var cell=new TerrainCell();
            foreach(TerrainPoint point in entry.Value) cell.Add(point);
            denseCells.Add(entry.Key,cell);
        }

        var selected=new List<SampleCandidate>();
        selected.AddRange(crestPoints.Values.Select(sample=>
            new SampleCandidate(sample.Point,double.NegativeInfinity,sample)));
        if(hasManualRegions&&placeOuterPointsOnPolygon) {
            foreach(TerrainPoint boundaryPoint in denseSamples.Values.SelectMany(samples=>samples)
                        .Where(point=>point.IsPolygonBoundary).Distinct()) {
                TerrainPoint projected=boundaryPoint with {
                    X=boundaryPoint.BoundaryX,
                    Y=boundaryPoint.BoundaryY
                };
                selected.Add(new SampleCandidate(projected,double.NegativeInfinity,null,true));
            }
        }
        var protectedEdgePairs=new HashSet<TerrainPointPair>();
        foreach(var entry in denseSamples) {
            List<TerrainPoint> samples=entry.Value;
            for(int i=0;i<samples.Count;i++) {
                for(int j=i+1;j<samples.Count;j++) {
                    if(Math.Abs(samples[i].Z-samples[j].Z)>elevationThreshold)
                        protectedEdgePairs.Add(CreatePointPair(samples[i],samples[j]));
                }
            }
        }
        foreach(var entry in denseCells) {
            for(long dx=-1;dx<=1;dx++) {
                for(long dy=-1;dy<=1;dy++) {
                    if(dx==0&&dy==0) continue;
                    var neighborKey=(entry.Key.X+dx,entry.Key.Y+dy);
                    if(neighborKey.Item1<entry.Key.X||
                       (neighborKey.Item1==entry.Key.X&&neighborKey.Item2<=entry.Key.Y)) continue;
                    if(!denseCells.TryGetValue(neighborKey,out var neighbor)) continue;
                    TerrainPoint point=entry.Value.SelectedPoint(hasManualRegions);
                    TerrainPoint neighborPoint=neighbor.SelectedPoint(hasManualRegions);
                    if(Math.Abs(point.Z-neighborPoint.Z)>elevationThreshold)
                        protectedEdgePairs.Add(CreatePointPair(point,neighborPoint));
                }
            }
        }
        var remaining=denseCells.Values.Select(cell=>cell.SelectedPoint(hasManualRegions)).ToList();
        double currentSpacing=denseSpacing;
        bool firstLevel=true;
        while(remaining.Count>0) {
            var levelCells=new Dictionary<(long X,long Y),TerrainCell>();
            if(firstLevel) {
                levelCells=denseCells;
                firstLevel=false;
            } else {
                foreach(TerrainPoint point in remaining) {
                    var key=((long)Math.Floor(point.X/currentSpacing),
                             (long)Math.Floor(point.Y/currentSpacing));
                    if(!levelCells.TryGetValue(key,out var cell)) levelCells[key]=cell=new TerrainCell();
                    cell.Add(point);
                }
            }
            if(currentSpacing>=maxSpacing-1e-9) {
                if(currentSpacing==denseSpacing) {
                    foreach(var entry in denseSamples)
                        selected.AddRange(entry.Value.Select(point=>new SampleCandidate(point,currentSpacing,null)));
                } else {
                    selected.AddRange(levelCells.Values.Select(cell=>
                        new SampleCandidate(cell.SelectedPoint(hasManualRegions),currentSpacing,null)));
                }
                break;
            }

            var roughCells=new HashSet<(long X,long Y)>();
            foreach(var entry in levelCells) {
                if(currentSpacing==denseSpacing&&entry.Value.MaxZ-entry.Value.MinZ>elevationThreshold)
                    roughCells.Add(entry.Key);
                for(long dx=-1;dx<=1;dx++) {
                    for(long dy=-1;dy<=1;dy++) {
                        if(dx==0&&dy==0) continue;
                        var neighborKey=(entry.Key.X+dx,entry.Key.Y+dy);
                        if(!levelCells.TryGetValue(neighborKey,out var neighbor)) continue;
                        TerrainPoint point=entry.Value.SelectedPoint(hasManualRegions);
                        TerrainPoint neighborPoint=neighbor.SelectedPoint(hasManualRegions);
                        if(Math.Abs(point.Z-neighborPoint.Z)>elevationThreshold) {
                            roughCells.Add(entry.Key);
                            roughCells.Add(neighborKey);
                            protectedEdgePairs.Add(CreatePointPair(point,neighborPoint));
                        }
                    }
                }
            }
            var smoothCandidates=new List<TerrainPoint>();
            foreach(var entry in levelCells) {
                if(roughCells.Contains(entry.Key)) {
                    if(currentSpacing==denseSpacing&&denseSamples.TryGetValue(entry.Key,out var samples))
                        selected.AddRange(samples.Select(point=>new SampleCandidate(point,currentSpacing,null)));
                    else
                        selected.Add(new SampleCandidate(
                            entry.Value.SelectedPoint(hasManualRegions),currentSpacing,null));
                }
                else smoothCandidates.Add(entry.Value.SelectedPoint(hasManualRegions));
            }
            if(smoothCandidates.Count==0) break;
            remaining=smoothCandidates;
            currentSpacing=Math.Min(maxSpacing,currentSpacing*growthFactor);
        }
        HashSet<TerrainPointPair> featureEdgePairs=RetainSlopeFeatures(selected,protectedEdgePairs);
        return EnforceMinimumPointSpacing(
            selected,minPointSpacing,highDifferenceMinSpacing,elevationThreshold,crestLineSpacing,
            featureEdgePairs);
    }

    static HashSet<TerrainPointPair> RetainSlopeFeatures(
        List<SampleCandidate> selected,HashSet<TerrainPointPair> edgePairs)
    {
        var neighbors=new Dictionary<TerrainPoint,HashSet<TerrainPoint>>();
        foreach(TerrainPointPair pair in edgePairs) {
            if(!neighbors.TryGetValue(pair.First,out var firstNeighbors))
                neighbors[pair.First]=firstNeighbors=new HashSet<TerrainPoint>();
            if(!neighbors.TryGetValue(pair.Second,out var secondNeighbors))
                neighbors[pair.Second]=secondNeighbors=new HashSet<TerrainPoint>();
            firstNeighbors.Add(pair.Second);
            secondNeighbors.Add(pair.First);
        }

        var edgePoints=neighbors.Keys.ToHashSet();
        var featurePoints=new HashSet<TerrainPoint>();
        foreach(var entry in neighbors) {
            bool hasHigher=entry.Value.Any(neighbor=>neighbor.Z>entry.Key.Z);
            bool hasLower=entry.Value.Any(neighbor=>neighbor.Z<entry.Key.Z);
            if(!hasHigher||!hasLower) featurePoints.Add(entry.Key);
        }
        selected.RemoveAll(candidate=>
            !candidate.Crest.HasValue&&edgePoints.Contains(candidate.Point)&&!featurePoints.Contains(candidate.Point));
        return edgePairs.Where(pair=>
            featurePoints.Contains(pair.First)&&featurePoints.Contains(pair.Second)).ToHashSet();
    }

    static Dictionary<(long X,long Y),List<TerrainPoint>> SelectSupportedDenseSamples(
        Dictionary<(long X,long Y),TerrainCell> cells,double elevationThreshold,double outlierThreshold,
        bool usePolygonMappingRule)
    {
        var samples=new Dictionary<(long X,long Y),List<TerrainPoint>>();
        foreach(var entry in cells) {
            TerrainCell cell=entry.Value;
            TerrainPoint selectedPoint=cell.SelectedPoint(usePolygonMappingRule);
            int neighboringCells=0;
            int bestSupport=0;
            int highestSupport=0;
            for(long dx=-1;dx<=1;dx++) {
                for(long dy=-1;dy<=1;dy++) {
                    if(dx==0&&dy==0) continue;
                    if(!cells.TryGetValue((entry.Key.X+dx,entry.Key.Y+dy),out var neighbor)) continue;
                    neighboringCells++;
                    TerrainPoint neighborPoint=neighbor.SelectedPoint(usePolygonMappingRule);
                    if(Math.Abs(neighborPoint.Z-selectedPoint.Z)<=outlierThreshold) bestSupport++;
                    if(!usePolygonMappingRule&&Math.Abs(neighbor.Best.Z-cell.Highest.Z)<=outlierThreshold)
                        highestSupport++;
                }
            }
            bool wellObserved=neighboringCells>=4;
            var kept=new List<TerrainPoint>(2);
            if(!wellObserved||bestSupport>=2) kept.Add(selectedPoint);
            if(!usePolygonMappingRule&&cell.Highest.Z-cell.Best.Z>elevationThreshold&&
               (cell.Highest.X!=cell.Best.X||cell.Highest.Y!=cell.Best.Y)&&
               highestSupport>=2)
                kept.Add(cell.Highest);
            if(kept.Count>0) samples.Add(entry.Key,kept);
        }
        return samples;
    }

    static TerrainPointPair CreatePointPair(TerrainPoint first,TerrainPoint second)
    {
        int comparison=first.X.CompareTo(second.X);
        if(comparison==0) comparison=first.Y.CompareTo(second.Y);
        if(comparison==0) comparison=first.Z.CompareTo(second.Z);
        if(comparison==0) comparison=first.Lod.CompareTo(second.Lod);
        if(comparison==0) comparison=first.SourceId.CompareTo(second.SourceId);
        return comparison<=0?new TerrainPointPair(first,second):new TerrainPointPair(second,first);
    }

    static List<TerrainPoint> EnforceMinimumPointSpacing(
        List<SampleCandidate> candidates,double minPointSpacing,
        double highDifferenceMinSpacing,double elevationThreshold,double crestLineSpacing,
        HashSet<TerrainPointPair> protectedEdgePairs)
    {
        var protectedEdgePoints=new HashSet<TerrainPoint>();
        foreach(TerrainPointPair pair in protectedEdgePairs) {
            protectedEdgePoints.Add(pair.First);
            protectedEdgePoints.Add(pair.Second);
        }
        var crestCandidates=SelectCrestCandidates(candidates,crestLineSpacing);
        var polygonBoundaryCandidates=candidates.Where(candidate=>candidate.IsPolygonBoundaryAnchor)
            .OrderBy(candidate=>candidate.Point.BoundaryDistance)
            .ThenBy(candidate=>candidate.Point.Z)
            .ThenByDescending(candidate=>candidate.Point.Lod)
            .ThenBy(candidate=>candidate.Point.X)
            .ThenBy(candidate=>candidate.Point.Y)
            .ToList();
        var ordinaryCandidates=candidates.Where(candidate=>
            !candidate.Crest.HasValue&&!candidate.IsPolygonBoundaryAnchor).ToList();
        ordinaryCandidates.Sort((first,second)=> {
            int comparison=first.Spacing.CompareTo(second.Spacing);
            if(comparison!=0) return comparison;
            comparison=protectedEdgePoints.Contains(second.Point).CompareTo(
                protectedEdgePoints.Contains(first.Point));
            if(comparison!=0) return comparison;
            comparison=first.Point.Z.CompareTo(second.Point.Z);
            if(comparison!=0) return comparison;
            comparison=second.Point.Lod.CompareTo(first.Point.Lod);
            if(comparison!=0) return comparison;
            comparison=first.Point.X.CompareTo(second.Point.X);
            return comparison!=0?comparison:first.Point.Y.CompareTo(second.Point.Y);
        });

        double minDistanceSquared=minPointSpacing*minPointSpacing;
        double highDifferenceDistanceSquared=highDifferenceMinSpacing*highDifferenceMinSpacing;
        double bucketSize=Math.Max(minPointSpacing,highDifferenceMinSpacing);
        var buckets=new Dictionary<(long X,long Y),List<TerrainPoint>>();
        var result=new List<TerrainPoint>();
        var anchorCoordinates=new HashSet<(double X,double Y)>();
        foreach(var candidate in crestCandidates) {
            TerrainPoint point=candidate.Point;
            var key=((long)Math.Floor(point.X/bucketSize),
                     (long)Math.Floor(point.Y/bucketSize));
            anchorCoordinates.Add((point.X,point.Y));
            if(!buckets.TryGetValue(key,out var crestBucket))
                buckets[key]=crestBucket=new List<TerrainPoint>();
            crestBucket.Add(point);
            result.Add(point);
        }
        foreach(SampleCandidate candidate in polygonBoundaryCandidates) {
            TerrainPoint point=candidate.Point;
            var key=((long)Math.Floor(point.X/bucketSize),
                     (long)Math.Floor(point.Y/bucketSize));
            bool tooClose=false;
            for(long dx=-1;dx<=1&&!tooClose;dx++) {
                for(long dy=-1;dy<=1&&!tooClose;dy++) {
                    if(!buckets.TryGetValue((key.Item1+dx,key.Item2+dy),out var nearby)) continue;
                    foreach(TerrainPoint existing in nearby) {
                        double differenceX=point.X-existing.X;
                        double differenceY=point.Y-existing.Y;
                        double distanceSquared=differenceX*differenceX+differenceY*differenceY;
                        TerrainPointPair pair=CreatePointPair(point,existing);
                        bool highDifferenceEdge=
                            Math.Abs(point.Z-existing.Z)>elevationThreshold||
                            protectedEdgePairs.Contains(pair);
                        double requiredDistanceSquared=highDifferenceEdge
                            ?highDifferenceDistanceSquared:minDistanceSquared;
                        if(distanceSquared<requiredDistanceSquared) {
                            tooClose=true;
                            break;
                        }
                    }
                }
            }
            if(tooClose) continue;
            anchorCoordinates.Add((point.X,point.Y));
            if(!buckets.TryGetValue(key,out var boundaryBucket))
                buckets[key]=boundaryBucket=new List<TerrainPoint>();
            boundaryBucket.Add(point);
            result.Add(point);
        }
        foreach(var candidate in ordinaryCandidates) {
            TerrainPoint point=candidate.Point;
            var key=((long)Math.Floor(point.X/bucketSize),
                     (long)Math.Floor(point.Y/bucketSize));
            bool tooClose=false;
            var pointsToReplace=new HashSet<TerrainPoint>();
            for(long dx=-1;dx<=1&&!tooClose;dx++) {
                for(long dy=-1;dy<=1&&!tooClose;dy++) {
                    if(!buckets.TryGetValue((key.Item1+dx,key.Item2+dy),out var nearby)) continue;
                    for(int i=0;i<nearby.Count;i++) {
                        TerrainPoint existing=nearby[i];
                        if(!anchorCoordinates.Contains((existing.X,existing.Y))) continue;
                        double differenceX=point.X-existing.X;
                        double differenceY=point.Y-existing.Y;
                        double distanceSquared=differenceX*differenceX+differenceY*differenceY;
                        TerrainPointPair pair=CreatePointPair(point,existing);
                        bool highDifferenceEdge=
                            Math.Abs(point.Z-existing.Z)>elevationThreshold||
                            protectedEdgePairs.Contains(pair);
                        double requiredDistanceSquared=highDifferenceEdge
                            ?highDifferenceDistanceSquared:minDistanceSquared;
                        if(distanceSquared<requiredDistanceSquared) {
                            tooClose=true;
                            break;
                        }
                    }
                }
            }
            if(tooClose) continue;
            for(long dx=-1;dx<=1&&!tooClose;dx++) {
                for(long dy=-1;dy<=1&&!tooClose;dy++) {
                    if(!buckets.TryGetValue((key.Item1+dx,key.Item2+dy),out var nearby)) continue;
                    for(int i=0;i<nearby.Count;i++) {
                        TerrainPoint existing=nearby[i];
                        if(anchorCoordinates.Contains((existing.X,existing.Y))) continue;
                        double differenceX=point.X-existing.X;
                        double differenceY=point.Y-existing.Y;
                        double distanceSquared=differenceX*differenceX+differenceY*differenceY;
                        TerrainPointPair pair=CreatePointPair(point,existing);
                        bool highDifferenceEdge=
                            Math.Abs(point.Z-existing.Z)>elevationThreshold||
                            protectedEdgePairs.Contains(pair);
                        double requiredDistanceSquared=highDifferenceEdge
                            ?highDifferenceDistanceSquared:minDistanceSquared;
                        if(distanceSquared>=requiredDistanceSquared) continue;
                        if(point.SourceId!=existing.SourceId) {
                            if(point.Z<existing.Z) pointsToReplace.Add(existing);
                            else {
                                tooClose=true;
                                break;
                            }
                        } else {
                            tooClose=true;
                            break;
                        }
                    }
                }
            }
            if(tooClose) continue;
            foreach(TerrainPoint existing in pointsToReplace) {
                var existingKey=((long)Math.Floor(existing.X/bucketSize),
                                 (long)Math.Floor(existing.Y/bucketSize));
                if(buckets.TryGetValue(existingKey,out var existingBucket))
                    existingBucket.Remove(existing);
                result.Remove(existing);
            }
            if(!buckets.TryGetValue(key,out var bucket)) buckets[key]=bucket=new List<TerrainPoint>();
            bucket.Add(point);
            result.Add(point);
        }
        return result;
    }

    static List<SampleCandidate> SelectCrestCandidates(
        IEnumerable<SampleCandidate> candidates,double minimumSpacing)
    {
        double minimumDistanceSquared=minimumSpacing*minimumSpacing;
        var selected=new List<SampleCandidate>();
        foreach(var featureGroup in candidates.Where(candidate=>candidate.Crest.HasValue)
                    .GroupBy(candidate=> {
                        CrestSample crest=candidate.Crest.GetValueOrDefault();
                        return (crest.Line,crest.Feature);
                    })) {
            CrestFeature feature=featureGroup.Key.Feature;
            IOrderedEnumerable<SampleCandidate> ordered=
                feature==CrestFeature.LeftCrest||feature==CrestFeature.RightCrest
                    ?featureGroup.OrderByDescending(candidate=>candidate.Point.Z)
                    :featureGroup.OrderBy(candidate=>candidate.Point.Z);
            ordered=ordered.ThenBy(candidate=>candidate.Crest.GetValueOrDefault().Station)
                .ThenByDescending(candidate=>candidate.Point.Lod);
            double bucketSize=minimumSpacing;
            var buckets=new Dictionary<(long X,long Y),List<TerrainPoint>>();
            foreach(SampleCandidate candidate in ordered) {
                TerrainPoint point=candidate.Point;
                var key=((long)Math.Floor(point.X/bucketSize),
                         (long)Math.Floor(point.Y/bucketSize));
                bool tooClose=false;
                for(long dx=-1;dx<=1&&!tooClose;dx++) {
                    for(long dy=-1;dy<=1&&!tooClose;dy++) {
                        if(!buckets.TryGetValue((key.Item1+dx,key.Item2+dy),out var nearby)) continue;
                        foreach(TerrainPoint existing in nearby) {
                            double differenceX=point.X-existing.X;
                            double differenceY=point.Y-existing.Y;
                            if(differenceX*differenceX+differenceY*differenceY<minimumDistanceSquared) {
                                tooClose=true;
                                break;
                            }
                        }
                    }
                }
                if(tooClose) continue;
                if(!buckets.TryGetValue(key,out var bucket))
                    buckets[key]=bucket=new List<TerrainPoint>();
                bucket.Add(point);
                selected.Add(candidate);
            }
        }
        return selected;
    }

    static long CreateDxf(string csv,string dxf,double denseSpacing,double elevationThreshold,
                          double outlierThreshold,double maxSpacing,double growthFactor,double minPointSpacing,
                          double highDifferenceMinSpacing,string? crestStationsCsv,double crestLineSpacing,
                          double crestPerpendicularMaxDistance,bool chooseFarthestToe,
                          double polygonBoundaryMappingDistance,
                          bool hasManualRegions,bool placeOuterPointsOnPolygon)
    {
        var points=SelectAdaptiveSamples(csv,denseSpacing,elevationThreshold,outlierThreshold,maxSpacing,
            growthFactor,minPointSpacing,highDifferenceMinSpacing,crestStationsCsv,crestLineSpacing,
            crestPerpendicularMaxDistance,chooseFarthestToe,polygonBoundaryMappingDistance,hasManualRegions,
            placeOuterPointsOnPolygon);
        string fullPath=Path.GetFullPath(dxf);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        string temporaryPath=fullPath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            double minX=points.Count==0?0:points.Min(p=>p.X);
            double minY=points.Count==0?0:points.Min(p=>p.Y);
            double minZ=points.Count==0?0:points.Min(p=>p.Z);
            double maxX=points.Count==0?0:points.Max(p=>p.X);
            double maxY=points.Count==0?0:points.Max(p=>p.Y);
            double maxZ=points.Count==0?0:points.Max(p=>p.Z);
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var dxfEncoding=Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
            using(var w=new StreamWriter(temporaryPath,false,dxfEncoding)) {
                void Pair(int code,string value){w.WriteLine(code);w.WriteLine(value);}
                string Coordinate(double value)=>value.ToString("G17",CultureInfo.InvariantCulture);
                string Elevation(double value)=>value.ToString("F2",CultureInfo.InvariantCulture);
                void Solid(double x1,double y1,double x2,double y2,double x3,double y3)
                {
                    Pair(0,"SOLID");Pair(8,"0");
                    Pair(10,Coordinate(x1));Pair(20,Coordinate(y1));Pair(30,"0.0");
                    Pair(11,Coordinate(x2));Pair(21,Coordinate(y2));Pair(31,"0.0");
                    Pair(12,Coordinate(x3));Pair(22,Coordinate(y3));Pair(32,"0.0");
                    Pair(13,Coordinate(x3));Pair(23,Coordinate(y3));Pair(33,"0.0");
                }

                Pair(0,"SECTION");Pair(2,"HEADER");
                Pair(9,"$ACADVER");Pair(1,"AC1009");
                Pair(9,"$INSBASE");Pair(10,"0.0");Pair(20,"0.0");Pair(30,"0.0");
                Pair(9,"$EXTMIN");Pair(10,Coordinate(minX));Pair(20,Coordinate(minY));Pair(30,Coordinate(minZ));
                Pair(9,"$EXTMAX");Pair(10,Coordinate(maxX));Pair(20,Coordinate(maxY));Pair(30,Coordinate(maxZ));
                Pair(9,"$LIMMIN");Pair(10,Coordinate(minX));Pair(20,Coordinate(minY));
                Pair(9,"$LIMMAX");Pair(10,Coordinate(maxX));Pair(20,Coordinate(maxY));
                Pair(9,"$TEXTSTYLE");Pair(7,"HZ");
                Pair(9,"$ATTMODE");Pair(70,"1");
                Pair(0,"ENDSEC");

                Pair(0,"SECTION");Pair(2,"TABLES");
                Pair(0,"TABLE");Pair(2,"LTYPE");Pair(70,"1");
                Pair(0,"LTYPE");Pair(2,"CONTINUOUS");Pair(70,"0");
                Pair(3,"Solid line");Pair(72,"65");Pair(73,"0");Pair(40,"0.0");
                Pair(0,"ENDTAB");
                Pair(0,"TABLE");Pair(2,"STYLE");Pair(70,"2");
                Pair(0,"STYLE");Pair(2,"HZ");Pair(70,"0");
                Pair(40,"0.0");Pair(41,"0.8");Pair(50,"0.0");Pair(71,"0");
                Pair(42,"0.2");Pair(3,"rs.shx");Pair(4,"hztxt.shx");
                Pair(0,"STYLE");Pair(2,"正等线体");Pair(70,"0");
                Pair(40,"0.0");Pair(41,"1.0");Pair(50,"0.0");Pair(71,"0");
                Pair(42,"0.2");Pair(3,"txt");Pair(4,"");
                Pair(0,"ENDTAB");
                Pair(0,"TABLE");Pair(2,"LAYER");Pair(70,"2");
                Pair(0,"LAYER");Pair(2,"0");Pair(70,"0");Pair(62,"7");Pair(6,"CONTINUOUS");
                Pair(0,"LAYER");Pair(2,"GCD");Pair(70,"0");Pair(62,"1");Pair(6,"CONTINUOUS");
                Pair(0,"ENDTAB");Pair(0,"ENDSEC");

                Pair(0,"SECTION");Pair(2,"BLOCKS");
                Pair(0,"BLOCK");Pair(8,"0");Pair(2,"GC200");Pair(70,"0");
                Pair(10,"0.0");Pair(20,"0.0");Pair(30,"0.0");Pair(3,"GC200");Pair(1,"");
                const int fillBands=31;
                const double markerRadius=0.25;
                for(int i=0;i<fillBands;i++) {
                    double topY=markerRadius-2*markerRadius*i/fillBands;
                    double bottomY=markerRadius-2*markerRadius*(i+1)/fillBands;
                    double topHalfWidth=Math.Sqrt(Math.Max(0,markerRadius*markerRadius-topY*topY));
                    double bottomHalfWidth=Math.Sqrt(Math.Max(0,markerRadius*markerRadius-bottomY*bottomY));
                    Solid(-topHalfWidth,topY,topHalfWidth,topY,-bottomHalfWidth,bottomY);
                    Solid(topHalfWidth,topY,bottomHalfWidth,bottomY,-bottomHalfWidth,bottomY);
                }
                Pair(0,"CIRCLE");Pair(8,"0");Pair(10,"0.0");Pair(20,"0.0");
                Pair(30,"0.0");Pair(40,"0.25");
                Pair(0,"ENDBLK");Pair(8,"0");
                Pair(0,"ENDSEC");
                Pair(0,"SECTION");Pair(2,"ENTITIES");
                foreach(var p in points) {
                    double attributeX=p.X+0.45;
                    Pair(0,"INSERT");Pair(8,"GCD");Pair(6,"CONTINUOUS");Pair(66,"1");
                    Pair(2,"GC200");Pair(10,Coordinate(p.X));Pair(20,Coordinate(p.Y));
                    Pair(30,Coordinate(p.Z));Pair(41,"0.5");Pair(42,"0.5");Pair(43,"0.5");
                    Pair(0,"ATTRIB");Pair(8,"GCD");Pair(6,"CONTINUOUS");
                    Pair(10,Coordinate(attributeX));Pair(20,Coordinate(p.Y-0.5));Pair(30,Coordinate(p.Z));
                    Pair(40,"1.0");Pair(1,Elevation(p.Z));Pair(41,"0.8");Pair(7,"正等线体");
                    Pair(11,Coordinate(attributeX));Pair(21,Coordinate(p.Y));Pair(31,Coordinate(p.Z));
                    Pair(2,"height");Pair(70,"0");Pair(74,"2");
                    Pair(0,"SEQEND");Pair(8,"GCD");
                }
                Pair(0,"ENDSEC");Pair(0,"EOF");
            }
            File.Move(temporaryPath,fullPath,true);
            return points.Count;
        } finally {
            if(File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }
}
