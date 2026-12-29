using System.Diagnostics;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace OSGB2CASS.WinForms;

public sealed class ManualAreaSelectionForm : Form
{
    public sealed record ImportedVectorShape(bool IsRegion,List<(double X,double Y)> Coordinates);

    readonly SelectionPreviewSource previewSource;
    readonly List<List<PointF>> regions;
    readonly List<List<PointF>> crestLines;
    readonly string imagePath;
    readonly string parserPath;
    readonly List<PointF> currentPoints=new();
    readonly Panel viewport=new() { Dock=DockStyle.Fill, AutoScroll=false, BackColor=Color.FromArgb(38,38,38) };
    readonly Label status=new() { Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft };
    readonly SelectionCanvas canvas;
    readonly NumericUpDown shapeLinePenWidth=new() {
        DecimalPlaces=2,Minimum=0.25M,Maximum=5M,Increment=0.25M,Value=1M,Width=68
    };
    ViewportMouseWheelFilter? viewportWheelFilter;
    const double MaximumZoom=8;
    double zoom=1;
    PointF viewOffset;
    PointF viewOffsetAtMouseDown;
    bool leftButtonDown;
    bool isPanning;
    Point mouseDownScreen;

    public IReadOnlyList<List<PointF>> SelectedRegions => regions;
    public IReadOnlyList<List<PointF>> SelectedCrestLines => crestLines;
    public decimal SelectedShapeLineWidth => shapeLinePenWidth.Value;
    public event Action<decimal>? ShapeLineWidthChanged;

    public ManualAreaSelectionForm(Bitmap preview,IEnumerable<List<PointF>> existingRegions,
                                   IEnumerable<List<PointF>> existingCrestLines,
                                   decimal initialShapeLineWidth,string imagePath,string parserPath)
        : this(new BitmapPreviewSource(preview),existingRegions,existingCrestLines,
               initialShapeLineWidth,imagePath,parserPath)
    {
    }

    public ManualAreaSelectionForm(SelectionPreviewSource previewSource,
                                   IEnumerable<List<PointF>> existingRegions,
                                   IEnumerable<List<PointF>> existingCrestLines,
                                   decimal initialShapeLineWidth,string imagePath,string parserPath)
    {
        ArgumentNullException.ThrowIfNull(previewSource);
        if(previewSource is not BitmapPreviewSource and not VirtualPreviewSource)
            throw new ArgumentException("不支持的影像预览来源。",nameof(previewSource));
        this.previewSource=previewSource;
        this.imagePath=Path.GetFullPath(imagePath);
        this.parserPath=Path.GetFullPath(parserPath);
        regions=existingRegions.Select(region=>new List<PointF>(region)).ToList();
        crestLines=existingCrestLines.Select(line=>new List<PointF>(line)).ToList();
        shapeLinePenWidth.Value=Math.Clamp(initialShapeLineWidth,
            shapeLinePenWidth.Minimum,shapeLinePenWidth.Maximum);
        canvas=new SelectionCanvas(previewSource,regions,crestLines,currentPoints,
                                   (float)shapeLinePenWidth.Value);
        Text="影像圈选范围与坎顶线";
        Width=1280;
        Height=900;
        MinimumSize=new Size(850,600);
        StartPosition=FormStartPosition.CenterParent;
        KeyPreview=true;

        var toolbar=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=1, RowCount=2 };
        toolbar.RowStyles.Add(new RowStyle(SizeType.Absolute,38));
        toolbar.RowStyles.Add(new RowStyle(SizeType.Absolute,38));
        var drawingToolbar=new TableLayoutPanel {
            Dock=DockStyle.Fill,Padding=new Padding(4,2,4,0),ColumnCount=4,RowCount=1,
            GrowStyle=TableLayoutPanelGrowStyle.FixedSize
        };
        drawingToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,112));
        drawingToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,96));
        drawingToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,132));
        drawingToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,76));
        var actionToolbar=new TableLayoutPanel {
            Dock=DockStyle.Fill,Padding=new Padding(4,0,4,0),ColumnCount=10,RowCount=1,
            GrowStyle=TableLayoutPanelGrowStyle.FixedSize
        };
        foreach(float width in new float[]{52,52,76,76,90,95,110,170,74,56})
            actionToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,width));
        var polygonMode=new RadioButton {
            Text="圈选取点范围",AutoSize=false,Width=112,Height=30,
            Checked=true,Padding=new Padding(0,5,0,0)
        };
        var crestMode=new RadioButton {
            Text="绘制坎顶线",AutoSize=false,Width=96,Height=30,
            Padding=new Padding(0,5,0,0)
        };
        var lineWidthLabel=new Label {
            Text="图形边线宽（像素）",AutoSize=false,Dock=DockStyle.Fill,
            TextAlign=ContentAlignment.MiddleLeft
        };
        var instructions=new Label {
            Text="范围模式：左键添加顶点，拖动平移；右键或 Backspace 撤销。可导入 DXF/KML；DXF 坐标需与影像一致，KML 按 WGS84 转换。",
            Dock=DockStyle.Fill,
            Padding=new Padding(8,7,8,0)
        };
        var zoomOut=new Button { Text="缩小", Width=52,Height=30 };
        var zoomIn=new Button { Text="放大", Width=52,Height=30 };
        var fit=new Button { Text="适应窗口", Width=76,Height=30 };
        var undo=new Button { Text="撤销一步", Width=76,Height=30 };
        var finish=new Button { Text="完成此图形", Width=92,Height=30 };
        var clear=new Button { Text="清除所有图形", Width=95,Height=30 };
        var import=new Button { Text="导入 DXF/KML", Width=110,Height=30 };
        var accept=new Button { Text="应用图形", Width=72,Height=30 };
        var cancel=new Button { Text="取消", Width=52,Height=30,DialogResult=DialogResult.Cancel };
        drawingToolbar.Controls.Add(polygonMode,0,0);
        drawingToolbar.Controls.Add(crestMode,1,0);
        drawingToolbar.Controls.Add(lineWidthLabel,2,0);
        drawingToolbar.Controls.Add(shapeLinePenWidth,3,0);
        actionToolbar.Controls.Add(zoomOut,0,0);
        actionToolbar.Controls.Add(zoomIn,1,0);
        actionToolbar.Controls.Add(fit,2,0);
        actionToolbar.Controls.Add(undo,3,0);
        actionToolbar.Controls.Add(finish,4,0);
        actionToolbar.Controls.Add(clear,5,0);
        actionToolbar.Controls.Add(import,6,0);
        actionToolbar.Controls.Add(status,7,0);
        actionToolbar.Controls.Add(accept,8,0);
        actionToolbar.Controls.Add(cancel,9,0);
        foreach(Control control in actionToolbar.Controls)
            control.Dock=DockStyle.Fill;
        toolbar.Controls.Add(drawingToolbar,0,0);
        toolbar.Controls.Add(actionToolbar,0,1);
        var layout=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=1, RowCount=3 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,76));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,34));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        viewport.Controls.Add(canvas);
        layout.Controls.Add(toolbar,0,0);
        layout.Controls.Add(instructions,0,1);
        layout.Controls.Add(viewport,0,2);
        Controls.Add(layout);
        AcceptButton=accept;
        CancelButton=cancel;

        zoomOut.Click+=(_,_)=>SetZoom(zoom/1.25);
        zoomIn.Click+=(_,_)=>SetZoom(zoom*1.25);
        fit.Click+=(_,_)=>FitImage();
        shapeLinePenWidth.ValueChanged+=(_,_)=> {
            canvas.SetShapeLineWidth((float)shapeLinePenWidth.Value);
            ShapeLineWidthChanged?.Invoke(shapeLinePenWidth.Value);
        };
        polygonMode.CheckedChanged+=(_,_)=> {
            if(polygonMode.Checked) {
                canvas.SetCrestMode(false);
                instructions.Text="范围模式：左键添加顶点，拖动平移；右键或 Backspace 撤销。可导入 DXF/KML；DXF 坐标需与影像一致，KML 按 WGS84 转换。";
                finish.Text="完成此范围";
                UpdateStatus();
            }
        };
        crestMode.CheckedChanged+=(_,_)=> {
            if(crestMode.Checked) {
                canvas.SetCrestMode(true);
                instructions.Text="坎顶线模式：左键添加折线顶点，拖动平移；右键或 Backspace 撤销。可导入 DXF/KML；DXF 坐标需与影像一致，KML 按 WGS84 转换。";
                finish.Text="完成此坎线";
                UpdateStatus();
            }
        };
        undo.Click+=(_,_)=> {
            if(currentPoints.Count>0) currentPoints.RemoveAt(currentPoints.Count-1);
            else if(crestMode.Checked&&crestLines.Count>0) crestLines.RemoveAt(crestLines.Count-1);
            else if(!crestMode.Checked&&regions.Count>0) regions.RemoveAt(regions.Count-1);
            canvas.Invalidate();
            UpdateStatus();
        };
        finish.Click+=(_,_)=>FinishCurrentShape(crestMode.Checked);
        clear.Click+=(_,_)=> {
            regions.Clear();
            crestLines.Clear();
            currentPoints.Clear();
            canvas.Invalidate();
            UpdateStatus();
        };
        import.Click+=async (_,_)=>await ImportVectorFile();
        accept.Click+=(_,_)=> {
            if(currentPoints.Count>0) {
                MessageBox.Show(this,"请先完成当前图形，或撤销未完成的顶点。","影像圈选");
                return;
            }
            if(regions.Count==0) {
                MessageBox.Show(this,"请至少圈选一个取点范围；范围外的坎线目标不会参与取点。","影像圈选");
                return;
            }
            DialogResult=DialogResult.OK;
            Close();
        };
        canvas.MouseDown+=CanvasMouseDown;
        canvas.MouseMove+=CanvasMouseMove;
        canvas.MouseUp+=CanvasMouseUp;
        canvas.MouseClick+=CanvasMouseClick;
        KeyDown+=(_,e)=> {
            if(e.KeyCode==Keys.Back) {
                if(currentPoints.Count>0) currentPoints.RemoveAt(currentPoints.Count-1);
                else if(crestMode.Checked&&crestLines.Count>0) crestLines.RemoveAt(crestLines.Count-1);
                else if(!crestMode.Checked&&regions.Count>0) regions.RemoveAt(regions.Count-1);
                canvas.Invalidate();
                UpdateStatus();
                e.Handled=true;
            } else if(e.KeyCode==Keys.Escape&&currentPoints.Count>0) {
                currentPoints.Clear();
                canvas.Invalidate();
                UpdateStatus();
                e.Handled=true;
            }
        };
        Shown+=(_,_)=> {
            FitImage();
            viewportWheelFilter=new ViewportMouseWheelFilter(viewport,delta=> {
                Point anchor=viewport.PointToClient(Control.MousePosition);
                SetZoom(zoom*(delta>0?1.2:1/1.2),anchor);
            });
            Application.AddMessageFilter(viewportWheelFilter);
        };
        viewport.Resize+=(_,_)=>{
            if(viewport.ClientSize.Width<=0||viewport.ClientSize.Height<=0) return;
            ClampViewOffset();
            UpdateCanvasView();
        };
        FormClosed+=(_,_)=>RemoveViewportWheelFilter();
        UpdateStatus();
    }

    async Task ImportVectorFile()
    {
        using var dialog=new OpenFileDialog {
            Filter="矢量文件 (*.dxf;*.kml)|*.dxf;*.kml|DXF 文件 (*.dxf)|*.dxf|KML 文件 (*.kml)|*.kml",
            CheckFileExists=true,
            Multiselect=false
        };
        if(dialog.ShowDialog(this)!=DialogResult.OK) return;
        try {
            List<ImportedVectorShape> shapes=Path.GetExtension(dialog.FileName).ToLowerInvariant() switch {
                ".dxf"=>ReadDxfShapes(dialog.FileName),
                ".kml"=>ReadKmlShapes(dialog.FileName),
                _=>throw new InvalidOperationException("仅支持 DXF 和 KML 文件。")
            };
            if(shapes.Count==0)
                throw new InvalidOperationException("文件中没有可导入的闭合多段线/面或线要素。");

            var coordinates=shapes.SelectMany(shape=>shape.Coordinates).ToList();
            bool isKml=Path.GetExtension(dialog.FileName).Equals(".kml",StringComparison.OrdinalIgnoreCase);
            List<PointF> mapped=await MapCoordinatesToImage(coordinates,isKml?"EPSG:4326":"IMAGE");
            int offset=0;
            int addedRegions=0;
            int addedCrestLines=0;
            foreach(ImportedVectorShape shape in shapes) {
                var points=mapped.Skip(offset).Take(shape.Coordinates.Count).ToList();
                offset+=shape.Coordinates.Count;
                if(shape.IsRegion) {
                    points=ClipPolygonToImage(points);
                    if(points.Count<3) continue;
                    regions.Add(points);
                    addedRegions++;
                } else {
                    foreach(List<PointF> clippedLine in ClipPolylineToImage(points)) {
                        if(clippedLine.Count<2) continue;
                        crestLines.Add(clippedLine);
                        addedCrestLines++;
                    }
                }
            }
            if(addedRegions==0&&addedCrestLines==0)
                throw new InvalidOperationException("文件中的要素没有可导入的有效顶点。");
            canvas.Invalidate();
            UpdateStatus();
            MessageBox.Show(this,$"已导入 {addedRegions} 个范围、{addedCrestLines} 条坎线。","导入完成",
                MessageBoxButtons.OK,MessageBoxIcon.Information);
        } catch(Exception ex) {
            MessageBox.Show(this,"导入矢量文件失败："+ex.Message,"导入失败",
                MessageBoxButtons.OK,MessageBoxIcon.Error);
        }
    }

    static List<PointF> ClipPolygonToImage(List<PointF> points)
    {
        List<PointF> clipped=points;
        clipped=ClipPolygonBoundary(clipped,point=>point.X>=0,
            (start,end)=>IntersectVertical(start,end,0));
        clipped=ClipPolygonBoundary(clipped,point=>point.X<=1,
            (start,end)=>IntersectVertical(start,end,1));
        clipped=ClipPolygonBoundary(clipped,point=>point.Y>=0,
            (start,end)=>IntersectHorizontal(start,end,0));
        clipped=ClipPolygonBoundary(clipped,point=>point.Y<=1,
            (start,end)=>IntersectHorizontal(start,end,1));
        if(clipped.Count>1&&DistanceSquared(clipped[0],clipped[^1])<1e-12f)
            clipped.RemoveAt(clipped.Count-1);
        return clipped;
    }

    static List<PointF> ClipPolygonBoundary(List<PointF> polygon,Func<PointF,bool> inside,
                                             Func<PointF,PointF,PointF> intersect)
    {
        if(polygon.Count==0) return polygon;
        var result=new List<PointF>();
        PointF previous=polygon[^1];
        bool previousInside=inside(previous);
        foreach(PointF current in polygon) {
            bool currentInside=inside(current);
            if(currentInside) {
                if(!previousInside) AddDistinct(result,intersect(previous,current));
                AddDistinct(result,current);
            } else if(previousInside) {
                AddDistinct(result,intersect(previous,current));
            }
            previous=current;
            previousInside=currentInside;
        }
        if(result.Count>1&&DistanceSquared(result[0],result[^1])<1e-12f)
            result.RemoveAt(result.Count-1);
        return result;
    }

    static PointF IntersectVertical(PointF start,PointF end,float x)
    {
        float ratio=(x-start.X)/(end.X-start.X);
        return new PointF(x,start.Y+(end.Y-start.Y)*ratio);
    }

    static PointF IntersectHorizontal(PointF start,PointF end,float y)
    {
        float ratio=(y-start.Y)/(end.Y-start.Y);
        return new PointF(start.X+(end.X-start.X)*ratio,y);
    }

    static List<List<PointF>> ClipPolylineToImage(IReadOnlyList<PointF> points)
    {
        var result=new List<List<PointF>>();
        var current=new List<PointF>();
        for(int i=1;i<points.Count;i++) {
            if(!TryClipSegment(points[i-1],points[i],out PointF start,out PointF end)) {
                if(current.Count>1) result.Add(current);
                current=new List<PointF>();
                continue;
            }
            if(current.Count==0) {
                current.Add(start);
                AddDistinct(current,end);
            } else if(DistanceSquared(current[^1],start)<1e-12f) {
                AddDistinct(current,end);
            } else {
                if(current.Count>1) result.Add(current);
                current=new List<PointF>{start};
                AddDistinct(current,end);
            }
        }
        if(current.Count>1) result.Add(current);
        return result;
    }

    static bool TryClipSegment(PointF start,PointF end,out PointF clippedStart,out PointF clippedEnd)
    {
        double deltaX=end.X-start.X;
        double deltaY=end.Y-start.Y;
        double first=0;
        double last=1;
        if(!ClipTest(-deltaX,start.X,ref first,ref last)||
           !ClipTest(deltaX,1-start.X,ref first,ref last)||
           !ClipTest(-deltaY,start.Y,ref first,ref last)||
           !ClipTest(deltaY,1-start.Y,ref first,ref last)) {
            clippedStart=default;
            clippedEnd=default;
            return false;
        }
        clippedStart=new PointF((float)Math.Clamp(start.X+first*deltaX,0,1),
                                (float)Math.Clamp(start.Y+first*deltaY,0,1));
        clippedEnd=new PointF((float)Math.Clamp(start.X+last*deltaX,0,1),
                              (float)Math.Clamp(start.Y+last*deltaY,0,1));
        return true;
    }

    static bool ClipTest(double p,double q,ref double first,ref double last)
    {
        if(Math.Abs(p)<1e-12) return q>=0;
        double ratio=q/p;
        if(p<0) {
            if(ratio>last) return false;
            if(ratio>first) first=ratio;
        } else {
            if(ratio<first) return false;
            if(ratio<last) last=ratio;
        }
        return true;
    }

    static void AddDistinct(List<PointF> points,PointF point)
    {
        if(points.Count==0||DistanceSquared(points[^1],point)>=1e-12f)
            points.Add(point);
    }

    static List<ImportedVectorShape> ReadDxfShapes(string path)
    {
        string[] lines=File.ReadAllLines(path);
        if(lines.Length%2!=0)
            throw new InvalidDataException("DXF 文件不是有效的 ASCII 格式。");
        var pairs=new List<(int Code,string Value)>(lines.Length/2);
        for(int i=0;i<lines.Length;i+=2) {
            if(!int.TryParse(lines[i].Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int code))
                throw new InvalidDataException($"DXF 第 {i+1} 行不是有效的组码。");
            pairs.Add((code,lines[i+1].Trim()));
        }
        var shapes=new List<ImportedVectorShape>();
        bool inEntities=false;
        for(int i=0;i<pairs.Count;) {
            if(pairs[i].Code!=0) { i++; continue; }
            if(pairs[i].Value=="SECTION"&&i+1<pairs.Count&&pairs[i+1].Code==2) {
                inEntities=pairs[i+1].Value=="ENTITIES";
                i+=2;
                continue;
            }
            if(!inEntities) { i++; continue; }
            if(pairs[i].Value=="ENDSEC") { inEntities=false; i++; continue; }

            string entity=pairs[i].Value;
            int end=i+1;
            while(end<pairs.Count&&pairs[end].Code!=0) end++;
            List<(int Code,string Value)> data=pairs.GetRange(i+1,end-i-1);
            i=end;
            if(entity=="LWPOLYLINE") {
                List<(double X,double Y)> points=ReadLightweightPolyline(data);
                bool closed=(GetInteger(data,70,0)&1)!=0;
                AddDxfShape(shapes,points,closed);
            } else if(entity=="LINE") {
                if(TryGetPoint(data,10,20,out var start)&&TryGetPoint(data,11,21,out var finish))
                    AddDxfShape(shapes,new List<(double X,double Y)>{start,finish},false);
            } else if(entity=="POLYLINE") {
                bool closed=(GetInteger(data,70,0)&1)!=0;
                var points=new List<(double X,double Y)>();
                while(i<pairs.Count&&pairs[i].Code==0&&pairs[i].Value=="VERTEX") {
                    int vertexEnd=i+1;
                    while(vertexEnd<pairs.Count&&pairs[vertexEnd].Code!=0) vertexEnd++;
                    if(TryGetPoint(pairs.GetRange(i+1,vertexEnd-i-1),10,20,out var point))
                        points.Add(point);
                    i=vertexEnd;
                }
                if(i<pairs.Count&&pairs[i].Code==0&&pairs[i].Value=="SEQEND") {
                    i++;
                    while(i<pairs.Count&&pairs[i].Code!=0) i++;
                }
                AddDxfShape(shapes,points,closed);
            }
        }
        return shapes;
    }

    static List<(double X,double Y)> ReadLightweightPolyline(List<(int Code,string Value)> data)
    {
        var xs=new List<double>();
        var ys=new List<double>();
        foreach(var pair in data) {
            if(pair.Code==10&&double.TryParse(pair.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double x))
                xs.Add(x);
            else if(pair.Code==20&&double.TryParse(pair.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double y))
                ys.Add(y);
        }
        if(xs.Count!=ys.Count)
            throw new InvalidDataException("DXF 轻量多段线坐标不完整。");
        return xs.Zip(ys,(x,y)=>(x,y)).ToList();
    }

    static int GetInteger(List<(int Code,string Value)> data,int code,int fallback)
    {
        foreach(var pair in data)
            if(pair.Code==code)
                return int.TryParse(pair.Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out int value)
                    ?value:fallback;
        return fallback;
    }

    static bool TryGetPoint(List<(int Code,string Value)> data,int xCode,int yCode,
                            out (double X,double Y) point)
    {
        double? x=null;
        double? y=null;
        foreach(var pair in data) {
            if(pair.Code==xCode&&double.TryParse(pair.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double parsedX))
                x=parsedX;
            if(pair.Code==yCode&&double.TryParse(pair.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double parsedY))
                y=parsedY;
        }
        if(x is double xValue&&y is double yValue&&double.IsFinite(xValue)&&double.IsFinite(yValue)) {
            point=(xValue,yValue);
            return true;
        }
        point=default;
        return false;
    }

    static void AddDxfShape(List<ImportedVectorShape> shapes,List<(double X,double Y)> points,bool closed)
    {
        if(closed&&points.Count>1&&points[0]==points[^1]) points.RemoveAt(points.Count-1);
        if(points.Count>=(closed?3:2))
            shapes.Add(new ImportedVectorShape(closed,points));
    }

    static List<ImportedVectorShape> ReadKmlShapes(string path)
    {
        using var reader=XmlReader.Create(path,new XmlReaderSettings {
            DtdProcessing=DtdProcessing.Prohibit,
            XmlResolver=null,
            IgnoreComments=true
        });
        XDocument document=XDocument.Load(reader);
        var shapes=new List<ImportedVectorShape>();
        foreach(XElement polygon in document.Descendants().Where(element=>element.Name.LocalName=="Polygon")) {
            XElement? coordinates=polygon.Descendants().FirstOrDefault(element=>
                element.Name.LocalName=="outerBoundaryIs")?.Descendants().FirstOrDefault(element=>
                element.Name.LocalName=="coordinates");
            if(coordinates==null) continue;
            List<(double X,double Y)> points=ReadKmlCoordinates(coordinates.Value);
            if(points.Count>1&&points[0]==points[^1]) points.RemoveAt(points.Count-1);
            if(points.Count>=3) shapes.Add(new ImportedVectorShape(true,points));
        }
        foreach(XElement line in document.Descendants().Where(element=>element.Name.LocalName=="LineString")) {
            XElement? coordinates=line.Elements().FirstOrDefault(element=>element.Name.LocalName=="coordinates");
            if(coordinates==null) continue;
            List<(double X,double Y)> points=ReadKmlCoordinates(coordinates.Value);
            if(points.Count>=2) shapes.Add(new ImportedVectorShape(false,points));
        }
        return shapes;
    }

    static List<(double X,double Y)> ReadKmlCoordinates(string text)
    {
        var points=new List<(double X,double Y)>();
        foreach(string tuple in text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)) {
            string[] ordinates=tuple.Split(',');
            if(ordinates.Length<2||
               !double.TryParse(ordinates[0],NumberStyles.Float,CultureInfo.InvariantCulture,out double longitude)||
               !double.TryParse(ordinates[1],NumberStyles.Float,CultureInfo.InvariantCulture,out double latitude)||
               !double.IsFinite(longitude)||!double.IsFinite(latitude))
                throw new InvalidDataException("KML 坐标格式错误，需为经度、纬度顺序。");
            points.Add((longitude,latitude));
        }
        return points;
    }

    async Task<List<PointF>> MapCoordinatesToImage(List<(double X,double Y)> coordinates,string sourceCrs)
    {
        string inputPath=Path.Combine(Path.GetTempPath(),"osgb2cass_coordinates_"+Guid.NewGuid().ToString("N")+".csv");
        string outputPath=Path.Combine(Path.GetTempPath(),"osgb2cass_mapped_"+Guid.NewGuid().ToString("N")+".csv");
        try {
            var rows=new List<string>(coordinates.Count+1){"x,y"};
            rows.AddRange(coordinates.Select(point=>point.X.ToString("R",CultureInfo.InvariantCulture)+","+
                point.Y.ToString("R",CultureInfo.InvariantCulture)));
            File.WriteAllLines(inputPath,rows,new System.Text.UTF8Encoding(false));
            var startInfo=new ProcessStartInfo(parserPath) {
                UseShellExecute=false,
                RedirectStandardError=true,
                RedirectStandardOutput=true,
                CreateNoWindow=true,
                WorkingDirectory=Path.GetDirectoryName(parserPath)!
            };
            startInfo.ArgumentList.Add("--map-coordinates");
            startInfo.ArgumentList.Add(imagePath);
            startInfo.ArgumentList.Add(sourceCrs);
            startInfo.ArgumentList.Add(inputPath);
            startInfo.ArgumentList.Add(outputPath);
            using var process=Process.Start(startInfo) ??
                throw new InvalidOperationException("无法启动坐标转换器。");
            Task<string> stderrTask=process.StandardError.ReadToEndAsync();
            Task<string> stdoutTask=process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            await Task.WhenAll(stderrTask,stdoutTask);
            string diagnostics=string.Join(Environment.NewLine,
                new[]{await stderrTask,await stdoutTask}.Where(value=>!string.IsNullOrWhiteSpace(value)));
            if(process.ExitCode!=0)
                throw new InvalidOperationException($"坐标转换失败，退出码 {process.ExitCode}。{Environment.NewLine}{diagnostics}");
            string[] mappedRows=File.ReadAllLines(outputPath);
            if(mappedRows.Length!=coordinates.Count+1||mappedRows[0]!="u,v")
                throw new InvalidDataException("坐标转换器返回的数据数量不正确。");
            var mapped=new List<PointF>(coordinates.Count);
            foreach(string row in mappedRows.Skip(1)) {
                string[] values=row.Split(',');
                if(values.Length!=2||
                   !float.TryParse(values[0],NumberStyles.Float,CultureInfo.InvariantCulture,out float u)||
                   !float.TryParse(values[1],NumberStyles.Float,CultureInfo.InvariantCulture,out float v)||
                   !float.IsFinite(u)||!float.IsFinite(v))
                    throw new InvalidDataException("坐标转换器返回了无效坐标。");
                mapped.Add(new PointF(u,v));
            }
            return mapped;
        } finally {
            if(File.Exists(inputPath)) File.Delete(inputPath);
            if(File.Exists(outputPath)) File.Delete(outputPath);
        }
    }

    void CanvasMouseClick(object? sender,MouseEventArgs e)
    {
        if(e.Button==MouseButtons.Right) {
            if(currentPoints.Count>0) currentPoints.RemoveAt(currentPoints.Count-1);
        }
        canvas.Invalidate();
        UpdateStatus();
    }

    void CanvasMouseDown(object? sender,MouseEventArgs e)
    {
        if(e.Button!=MouseButtons.Left) return;
        leftButtonDown=true;
        isPanning=false;
        mouseDownScreen=canvas.PointToScreen(e.Location);
        viewOffsetAtMouseDown=viewOffset;
        canvas.Capture=true;
    }

    void CanvasMouseMove(object? sender,MouseEventArgs e)
    {
        if(!leftButtonDown||(Control.MouseButtons&MouseButtons.Left)==0) return;
        Point screen=Control.MousePosition;
        if(!isPanning&&HasExceededDragThreshold(screen)) {
            isPanning=true;
            canvas.Cursor=Cursors.SizeAll;
        }
        if(isPanning) SetPanPosition(screen);
    }

    void CanvasMouseUp(object? sender,MouseEventArgs e)
    {
        if(e.Button!=MouseButtons.Left||!leftButtonDown) return;
        Point screen=Control.MousePosition;
        if(!isPanning&&HasExceededDragThreshold(screen)) {
            isPanning=true;
            canvas.Cursor=Cursors.SizeAll;
        }
        if(isPanning) SetPanPosition(screen);
        else AddCurrentPoint(e.Location);
        leftButtonDown=false;
        isPanning=false;
        canvas.Capture=false;
        canvas.Cursor=Cursors.Cross;
        canvas.Invalidate();
        UpdateStatus();
    }

    bool HasExceededDragThreshold(Point screen)
    {
        Size threshold=SystemInformation.DragSize;
        return Math.Abs(screen.X-mouseDownScreen.X)>=Math.Max(1,threshold.Width/2)||
               Math.Abs(screen.Y-mouseDownScreen.Y)>=Math.Max(1,threshold.Height/2);
    }

    void SetPanPosition(Point screen)
    {
        int deltaX=screen.X-mouseDownScreen.X;
        int deltaY=screen.Y-mouseDownScreen.Y;
        viewOffset=new PointF(viewOffsetAtMouseDown.X+deltaX,viewOffsetAtMouseDown.Y+deltaY);
        ClampViewOffset();
        UpdateCanvasView();
    }

    void AddCurrentPoint(Point location)
    {
        if(zoom<=0) return;
        double imageX=(location.X-viewOffset.X)/zoom;
        double imageY=(location.Y-viewOffset.Y)/zoom;
        if(imageX<0||imageY<0||imageX>previewSource.Width||imageY>previewSource.Height) return;
        var point=new PointF(Math.Clamp((float)(imageX/previewSource.Width),0,1),
                             Math.Clamp((float)(imageY/previewSource.Height),0,1));
        if(currentPoints.Count==0||DistanceSquared(currentPoints[^1],point)>0.00000001f)
            currentPoints.Add(point);
    }

    static float DistanceSquared(PointF first,PointF second)
    {
        float x=first.X-second.X;
        float y=first.Y-second.Y;
        return x*x+y*y;
    }

    void FinishCurrentShape(bool isCrestLine)
    {
        int minimumVertices=isCrestLine?2:3;
        if(currentPoints.Count<minimumVertices) {
            MessageBox.Show(this,isCrestLine?"坎顶线至少需要两个顶点。":"取点范围至少需要三个顶点。","影像圈选");
            return;
        }
        if(isCrestLine) crestLines.Add(new List<PointF>(currentPoints));
        else regions.Add(new List<PointF>(currentPoints));
        currentPoints.Clear();
        canvas.Invalidate();
        UpdateStatus();
    }

    void UpdateStatus()
    {
        status.Text=$"范围 {regions.Count}；坎线 {crestLines.Count}；当前 {currentPoints.Count} 点";
    }

    double GetFitZoom()
    {
        double width=Math.Max(1,viewport.ClientSize.Width);
        double height=Math.Max(1,viewport.ClientSize.Height);
        return Math.Min(1,Math.Min(width/previewSource.Width,height/previewSource.Height));
    }

    double GetMinimumZoom()
    {
        return Math.Max(0.001,Math.Min(0.08,GetFitZoom()*0.5));
    }

    void FitImage()
    {
        if(viewport.ClientSize.Width<=0||viewport.ClientSize.Height<=0) return;
        zoom=GetFitZoom();
        double width=previewSource.Width*zoom;
        double height=previewSource.Height*zoom;
        viewOffset=new PointF((float)((viewport.ClientSize.Width-width)/2),
                              (float)((viewport.ClientSize.Height-height)/2));
        ClampViewOffset();
        UpdateCanvasView();
    }

    void SetZoom(double value,PointF? anchor=null)
    {
        PointF pivot=anchor??new PointF(viewport.ClientSize.Width/2f,viewport.ClientSize.Height/2f);
        double oldZoom=Math.Max(0.000001,zoom);
        double imageX=(pivot.X-viewOffset.X)/oldZoom;
        double imageY=(pivot.Y-viewOffset.Y)/oldZoom;
        zoom=Math.Clamp(value,GetMinimumZoom(),MaximumZoom);
        viewOffset=new PointF((float)(pivot.X-imageX*zoom),(float)(pivot.Y-imageY*zoom));
        ClampViewOffset();
        UpdateCanvasView();
    }

    void ClampViewOffset()
    {
        double viewWidth=viewport.ClientSize.Width;
        double viewHeight=viewport.ClientSize.Height;
        if(viewWidth<=0||viewHeight<=0) return;
        double imageWidth=previewSource.Width*zoom;
        double imageHeight=previewSource.Height*zoom;
        float x=imageWidth<=viewWidth
            ?(float)((viewWidth-imageWidth)/2)
            :Math.Clamp(viewOffset.X,(float)(viewWidth-imageWidth),0f);
        float y=imageHeight<=viewHeight
            ?(float)((viewHeight-imageHeight)/2)
            :Math.Clamp(viewOffset.Y,(float)(viewHeight-imageHeight),0f);
        viewOffset=new PointF(x,y);
    }

    void UpdateCanvasView()
    {
        canvas.SetView(zoom,viewOffset);
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing) {
            RemoveViewportWheelFilter();
            previewSource.Dispose();
        }
        base.Dispose(disposing);
    }

    void RemoveViewportWheelFilter()
    {
        if(viewportWheelFilter==null) return;
        Application.RemoveMessageFilter(viewportWheelFilter);
        viewportWheelFilter=null;
    }

    sealed class ViewportMouseWheelFilter : IMessageFilter
    {
        readonly Control viewport;
        readonly Action<int> onWheel;

        public ViewportMouseWheelFilter(Control viewport,Action<int> onWheel)
        {
            this.viewport=viewport;
            this.onWheel=onWheel;
        }

        public bool PreFilterMessage(ref Message message)
        {
            if(message.Msg!=0x020A||viewport.IsDisposed||!viewport.Visible||
               !viewport.RectangleToScreen(viewport.ClientRectangle).Contains(Control.MousePosition))
                return false;
            int delta=unchecked((short)(message.WParam.ToInt64()>>16));
            if(delta==0) return false;
            onWheel(delta);
            return true;
        }
    }

    sealed class SelectionCanvas : Control
    {
        readonly SelectionPreviewSource source;
        readonly VirtualPreviewSource? virtualSource;
        readonly IReadOnlyList<List<PointF>> regions;
        readonly IReadOnlyList<List<PointF>> crestLines;
        readonly IReadOnlyList<PointF> current;
        readonly System.Windows.Forms.Timer virtualRenderTimer;
        float shapeLineWidth;
        bool crestMode;
        double zoom=1;
        PointF viewOffset;
        string? renderError;

        public SelectionCanvas(SelectionPreviewSource source,
                               IReadOnlyList<List<PointF>> regions,
                               IReadOnlyList<List<PointF>> crestLines,IReadOnlyList<PointF> current,
                               float shapeLineWidth)
        {
            this.source=source;
            virtualSource=source as VirtualPreviewSource;
            this.regions=regions;
            this.crestLines=crestLines;
            this.current=current;
            this.shapeLineWidth=shapeLineWidth;
            Dock=DockStyle.Fill;
            BackColor=Color.FromArgb(38,38,38);
            DoubleBuffered=true;
            TabStop=true;
            Cursor=Cursors.Cross;
            virtualRenderTimer=new System.Windows.Forms.Timer { Interval=60 };
            virtualRenderTimer.Tick+=(_,_)=> {
                virtualRenderTimer.Stop();
                RequestVirtualView();
            };
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing) {
                virtualRenderTimer.Stop();
                virtualRenderTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        public void SetCrestMode(bool enabled)
        {
            crestMode=enabled;
            Invalidate();
        }

        public void SetShapeLineWidth(float width)
        {
            shapeLineWidth=width;
            Invalidate();
        }

        public void SetView(double zoom,PointF offset)
        {
            this.zoom=zoom;
            viewOffset=offset;
            ScheduleVirtualView();
            Invalidate();
        }

        void ScheduleVirtualView()
        {
            if(virtualSource==null||IsDisposed) return;
            if(!virtualRenderTimer.Enabled) virtualRenderTimer.Start();
        }

        void RequestVirtualView()
        {
            if(virtualSource==null||IsDisposed) return;
            if(!TryBuildVirtualRequest(out int sourceX,out int sourceY,out int sourceWidth,
                                        out int sourceHeight,out int outputWidth,out int outputHeight))
                return;
            virtualSource.RequestView(sourceX,sourceY,sourceWidth,sourceHeight,outputWidth,outputHeight,
                _=> {
                    if(IsDisposed) return;
                    renderError=null;
                    Invalidate();
                },
                message=> {
                    if(IsDisposed) return;
                    renderError=message;
                    Invalidate();
                });
        }

        bool TryBuildVirtualRequest(out int sourceX,out int sourceY,out int sourceWidth,
                                    out int sourceHeight,out int outputWidth,out int outputHeight)
        {
            sourceX=sourceY=sourceWidth=sourceHeight=outputWidth=outputHeight=0;
            if(zoom<=0||source.Width<=0||source.Height<=0||
               ClientSize.Width<=0||ClientSize.Height<=0) return false;
            double viewLeft=(0-viewOffset.X)/zoom;
            double viewTop=(0-viewOffset.Y)/zoom;
            double viewRight=(ClientSize.Width-viewOffset.X)/zoom;
            double viewBottom=(ClientSize.Height-viewOffset.Y)/zoom;
            double margin=140.0/zoom;
            double left=Math.Clamp(viewLeft-margin,0,source.Width);
            double top=Math.Clamp(viewTop-margin,0,source.Height);
            double right=Math.Clamp(viewRight+margin,0,source.Width);
            double bottom=Math.Clamp(viewBottom+margin,0,source.Height);
            if(right<=left||bottom<=top) return false;
            sourceX=Math.Clamp((int)Math.Floor(left),0,source.Width-1);
            sourceY=Math.Clamp((int)Math.Floor(top),0,source.Height-1);
            int rightPixel=Math.Clamp((int)Math.Ceiling(right),sourceX+1,source.Width);
            int bottomPixel=Math.Clamp((int)Math.Ceiling(bottom),sourceY+1,source.Height);
            sourceWidth=rightPixel-sourceX;
            sourceHeight=bottomPixel-sourceY;
            outputWidth=Math.Max(1,(int)Math.Floor(sourceWidth*zoom+0.5));
            outputHeight=Math.Max(1,(int)Math.Floor(sourceHeight*zoom+0.5));
            return true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.Clear(BackColor);
            e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            if(virtualSource!=null) DrawVirtualImage(e.Graphics);
            else DrawBitmapImage(e.Graphics);
            using var fill=new SolidBrush(Color.FromArgb(75,35,190,90));
            using var outline=new Pen(Color.LimeGreen,shapeLineWidth);
            foreach(var region in regions) {
                if(region.Count<3) continue;
                PointF[] points=region.Select(ToCanvas).ToArray();
                e.Graphics.FillPolygon(fill,points);
                e.Graphics.DrawPolygon(outline,points);
            }
            using(var crestPen=new Pen(Color.DeepSkyBlue,shapeLineWidth)) {
                foreach(var crestLine in crestLines) {
                    if(crestLine.Count<2) continue;
                    e.Graphics.DrawLines(crestPen,crestLine.Select(ToCanvas).ToArray());
                }
            }
            if(current.Count>0) {
                PointF[] points=current.Select(ToCanvas).ToArray();
                Color currentColor=crestMode?Color.DeepSkyBlue:Color.Yellow;
                using var line=new Pen(currentColor,shapeLineWidth);
                using var marker=new SolidBrush(currentColor);
                if(points.Length>1) e.Graphics.DrawLines(line,points);
                foreach(PointF point in points)
                    e.Graphics.FillEllipse(marker,point.X-4,point.Y-4,8,8);
            }
        }

        void DrawVirtualImage(Graphics graphics)
        {
            if(virtualSource==null||zoom<=0||source.Width<=0||source.Height<=0) return;
            var views=virtualSource.CachedViews;
            if(views.Count==0) {
                string message=renderError??"正在加载高分辨率影像…";
                Color color=renderError!=null?Color.FromArgb(255,190,170):Color.Gainsboro;
                TextRenderer.DrawText(graphics,message,Font,ClientRectangle,color,
                    TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.WordBreak);
                return;
            }
            VirtualView[] ordered=views
                .OrderByDescending(view=>view.SourceWidth/(double)Math.Max(1,view.Bitmap.Width))
                .ToArray();
            foreach(VirtualView view in ordered) DrawVirtualView(graphics,view);
            if(renderError!=null) {
                var errorArea=new Rectangle(12,12,Math.Max(1,ClientSize.Width-24),64);
                TextRenderer.DrawText(graphics,"影像分块加载失败："+renderError,Font,errorArea,
                    Color.FromArgb(255,190,170),TextFormatFlags.HorizontalCenter|TextFormatFlags.WordBreak);
            }
        }

        void DrawVirtualView(Graphics graphics,VirtualView view)
        {
            float left=(float)(viewOffset.X+view.SourceX*zoom);
            float top=(float)(viewOffset.Y+view.SourceY*zoom);
            float width=(float)(view.SourceWidth*zoom);
            float height=(float)(view.SourceHeight*zoom);
            if(width<=0||height<=0) return;
            var destination=new RectangleF(left,top,width,height);
            RectangleF visible=RectangleF.Intersect(destination,
                new RectangleF(0,0,ClientSize.Width,ClientSize.Height));
            if(visible.Width<=0||visible.Height<=0) return;
            double renderScaleX=view.Bitmap.Width/(double)view.SourceWidth;
            double renderScaleY=view.Bitmap.Height/(double)view.SourceHeight;
            double relativeX=zoom/Math.Max(0.000001,renderScaleX);
            double relativeY=zoom/Math.Max(0.000001,renderScaleY);
            graphics.InterpolationMode=relativeX>=0.995&&relativeY>=0.995
                ?System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor
                :System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
            graphics.DrawImage(view.Bitmap,destination,
                new RectangleF(0,0,view.Bitmap.Width,view.Bitmap.Height),GraphicsUnit.Pixel);
        }

        void DrawBitmapImage(Graphics graphics)
        {
            if(source is not BitmapPreviewSource bitmapSource) return;
            Bitmap image=bitmapSource.Image;
            IReadOnlyList<Bitmap> levels=bitmapSource.Levels;
            if(zoom<=0||image.Width<=0||image.Height<=0) return;
            double displayWidth=image.Width*zoom;
            double displayHeight=image.Height*zoom;
            RectangleF fullDestination=new((float)viewOffset.X,(float)viewOffset.Y,
                                           (float)displayWidth,(float)displayHeight);
            RectangleF visible=RectangleF.Intersect(fullDestination,
                new RectangleF(0,0,ClientSize.Width,ClientSize.Height));
            if(visible.Width<=0||visible.Height<=0) return;
            double sourceLeft=Math.Clamp((visible.Left-viewOffset.X)/zoom,0d,image.Width);
            double sourceTop=Math.Clamp((visible.Top-viewOffset.Y)/zoom,0d,image.Height);
            double sourceRight=Math.Clamp((visible.Right-viewOffset.X)/zoom,0d,image.Width);
            double sourceBottom=Math.Clamp((visible.Bottom-viewOffset.Y)/zoom,0d,image.Height);
            if(sourceRight<=sourceLeft||sourceBottom<=sourceTop) return;
            Bitmap sourceBitmap=ChooseSource(image,levels,displayWidth,displayHeight);
            double scaleX=sourceBitmap.Width/(double)image.Width;
            double scaleY=sourceBitmap.Height/(double)image.Height;
            float left=(float)(sourceLeft*scaleX);
            float top=(float)(sourceTop*scaleY);
            float right=(float)(sourceRight*scaleX);
            float bottom=(float)(sourceBottom*scaleY);
            left=Math.Clamp(left,0f,sourceBitmap.Width);
            top=Math.Clamp(top,0f,sourceBitmap.Height);
            right=Math.Clamp(right,left,sourceBitmap.Width);
            bottom=Math.Clamp(bottom,top,sourceBitmap.Height);
            if(right<=left||bottom<=top) return;
            double effectiveScale=zoom/Math.Max(0.000001,scaleX);
            graphics.InterpolationMode=effectiveScale>=1
                ?System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor
                :System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
            using var attributes=new System.Drawing.Imaging.ImageAttributes();
            attributes.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
            graphics.DrawImage(sourceBitmap,Rectangle.Round(visible),left,top,right-left,bottom-top,
                               GraphicsUnit.Pixel,attributes);
        }

        static Bitmap ChooseSource(Bitmap image,IReadOnlyList<Bitmap> levels,
                                   double displayWidth,double displayHeight)
        {
            for(int i=levels.Count-1;i>=0;--i) {
                Bitmap level=levels[i];
                if(level.Width>=displayWidth&&level.Height>=displayHeight) return level;
            }
            return image;
        }

        PointF ToCanvas(PointF normalized)=>new(
            (float)(viewOffset.X+normalized.X*source.Width*zoom),
            (float)(viewOffset.Y+normalized.Y*source.Height*zoom));
    }
}
