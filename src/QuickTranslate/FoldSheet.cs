using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace QuickTranslate;

// A continuous sheet: each pair of neighbours shares its hinge vertices.
// The extra row at either end carries the overlay shadow and mini pointer.
internal sealed class FoldSheet
{
    private readonly MeshGeometry3D mesh = new();
    private readonly Viewport3DVisual viewport = new();
    private readonly DrawingBrush paper = new() { ViewboxUnits = BrushMappingMode.Absolute };
    private readonly VisualBrush projection;
    private readonly DrawingGroup cover = new(), lighting = new();
    private static readonly Brush creases = Creases();
    private static readonly Brush edge = new SolidColorBrush(Color.FromRgb(247, 249, 255));
    private static readonly Brush shadow = new SolidColorBrush(Color.FromArgb(6, 38, 52, 87));

    internal FoldSheet()
    {
        var indices = new Int32Collection();
        for (int i = 0; i < 12; i += 2)
        {
            indices.Add(i); indices.Add(i + 2); indices.Add(i + 1);
            indices.Add(i + 1); indices.Add(i + 2); indices.Add(i + 3);
        }
        indices.Freeze();
        mesh.TriangleIndices = indices;
        // At z=0 the viewport extends from -1 to 1 horizontally.
        viewport.Camera = new PerspectiveCamera(new Point3D(0, 0, 1), new Vector3D(0, 0, -1),
            new Vector3D(0, 1, 0), 90) { NearPlaneDistance = .1, FarPlaneDistance = 10 };
        viewport.Children.Add(new ModelVisual3D { Content = new AmbientLight(Colors.White) });
        viewport.Children.Add(new ModelVisual3D { Content = new GeometryModel3D(mesh, new DiffuseMaterial(paper)) });
        projection = new VisualBrush(viewport) { ViewboxUnits = BrushMappingMode.Absolute, AutoLayoutContent = false };
    }

    private static Brush Creases()
    {
        var shading = new LinearGradientBrush { StartPoint = new Point(.5, 0), EndPoint = new Point(.5, 1) };
        void Stop(double offset, byte opacity) =>
            shading.GradientStops.Add(new GradientStop(Color.FromArgb(opacity, 66, 87, 121), offset));
        for (int row = 0; row < 2; row++)
        {
            double y = row * .5;
            Stop(y, 12);
            Stop(y + .20, 62);
            Stop(y + .25, 99);
            Stop(y + .25, 158);
            Stop(y + .30, 120);
            Stop(y + .50, 71);
        }
        shading.Freeze();
        return shading;
    }

    private void SetTexture(DrawingGroup texture, Size size, Rect face, double dpi)
    {
        double radius = Math.Min(12 * dpi, face.Height * .15);
        // Home's rounded corners belong to DWM, so its client snapshot is
        // square. Clip the ink and the lighting together to avoid white tips.
        if (face.Left == 0)
            texture.ClipGeometry = new RectangleGeometry(face, radius, radius);
        using (var ink = cover.Open())
            ink.DrawRoundedRectangle(edge, null, face, radius, radius);
        using (var ink = lighting.Open())
            ink.DrawRoundedRectangle(creases, null, face, radius, radius);
        texture.Children.Add(cover);
        texture.Children.Add(lighting);
        paper.Viewbox = new Rect(size);
        paper.Drawing = texture;

        // Texture coordinates depend only on the card and its shadow margin.
        var uv = new PointCollection(14);
        for (int row = -1; row <= 5; row++)
        {
            var v = row < 0 ? 0 : row > 4 ? 1 : (face.Top + face.Height * row / 4) / size.Height;
            uv.Add(new Point(0, v));
            uv.Add(new Point(1, v));
        }
        uv.Freeze();
        mesh.TextureCoordinates = uv;
    }

    internal void Draw(DrawingContext dc, DrawingGroup texture, Size size, double margin,
        double width, double height, double depth, double bend, double closed, double dpi)
    {
        var face = new Rect(size);
        face.Inflate(-margin, -margin);
        if (paper.Drawing != texture) SetTexture(texture, size, face, dpi);
        cover.Opacity = closed;
        lighting.Opacity = bend;

        double w = width * size.Width / face.Width, h = height * size.Height / face.Height;
        var positions = new Point3DCollection(14);
        var uv = mesh.TextureCoordinates;
        for (int row = 0; row < 7; row++)
        {
            double y = (1 - 2 * uv[2 * row].Y) * h / w;
            double z = row is 2 or 4 ? depth : 0;
            positions.Add(new Point3D(-1, y, -z));
            positions.Add(new Point3D(1, y, -z));
        }
        positions.Freeze();
        mesh.Positions = positions;
        projection.Viewbox = viewport.Viewport = new Rect(0, 0, w, h);

        dc.PushOpacity(bend);
        for (int i = 1; i <= 6; i++)
        {
            var bounds = new Rect(-width / 2, 10 * dpi - height / 2, width, height);
            bounds.Inflate(i * 2 * dpi, i * 2 * dpi);
            dc.DrawRoundedRectangle(shadow, null, bounds, 12 * dpi, 12 * dpi);
        }
        dc.Pop();
        dc.DrawRectangle(projection, null, new Rect(-w / 2, -h / 2, w, h));
    }
}
