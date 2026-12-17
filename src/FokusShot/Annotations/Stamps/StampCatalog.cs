using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FokusShot.Core;

namespace FokusShot.Annotations.Stamps;

public static class StampCatalog
{
    private sealed class CustomStampJson
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? ShortName { get; set; }
        public string PathData { get; set; } = string.Empty;
        public double DefaultWidth { get; set; } = 72;
        public double DefaultHeight { get; set; } = 72;
        public string? DefaultLabel { get; set; }
    }

    private static readonly List<StampDefinition> AllDefinitions = new();
    private static readonly Dictionary<string, StampDefinition> ById = new(StringComparer.OrdinalIgnoreCase);

    static StampCatalog()
    {
        RegisterBuiltIns();
        LoadCustomStamps();
    }

    public static IReadOnlyList<StampDefinition> All => AllDefinitions;

    public static IReadOnlyList<StampDefinition> GetByCategory(StampCategory category) =>
        AllDefinitions.Where(d => d.Category == category).ToList();

    public static StampDefinition? FindById(string? id) =>
        !string.IsNullOrWhiteSpace(id) && ById.TryGetValue(id, out var def) ? def : null;

    public static StampDefinition GetOrDefault(string? id) =>
        FindById(id) ?? AllDefinitions[0];

    public static bool HasCustomStamps => AllDefinitions.Any(d => d.Category == StampCategory.Custom);

    public static void ReloadCustomStamps()
    {
        AllDefinitions.RemoveAll(d => d.Category == StampCategory.Custom);
        foreach (var key in ById.Where(kv => kv.Value.Category == StampCategory.Custom).Select(kv => kv.Key).ToList())
            ById.Remove(key);
        LoadCustomStamps();
    }

    private static void Register(StampDefinition def)
    {
        if (ById.ContainsKey(def.Id)) return;
        AllDefinitions.Add(def);
        ById[def.Id] = def;
    }

    private static void RegisterBuiltIns()
    {
        // ==========================================
        // 1. ЗРА и КИПиА (ГОСТ / P&ID)
        // ==========================================
        Register(new("zra_gate_valve", "Gate valve", "Gate", StampCategory.ZraKip, 72, 64, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            DrawPipeStubs(dc, r, pen, 0.04, 0.20, 0.80, 0.96, 0.65);
            DrawButterfly(dc, r, pen, 0.20, 0.80, 0.42, 0.88, 0.65);
            // Шток + маховик
            dc.DrawLine(pen, P(r, 0.50, 0.65), P(r, 0.50, 0.18));
            dc.DrawLine(pen, P(r, 0.30, 0.18), P(r, 0.70, 0.18));
        }));

        Register(new("zra_globe_valve", "Globe valve", "Globe", StampCategory.ZraKip, 72, 64, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var brush = Brush(c);
            DrawPipeStubs(dc, r, pen, 0.04, 0.20, 0.80, 0.96, 0.65);
            DrawButterfly(dc, r, pen, 0.20, 0.80, 0.42, 0.88, 0.65);
            dc.DrawEllipse(brush, null, P(r, 0.50, 0.65), Math.Max(3.0, t * 1.15), Math.Max(3.0, t * 1.15));
            dc.DrawLine(pen, P(r, 0.50, 0.65), P(r, 0.50, 0.18));
            dc.DrawLine(pen, P(r, 0.34, 0.18), P(r, 0.66, 0.18));
        }));

        Register(new("zra_ball_valve", "Ball valve", "Ball", StampCategory.ZraKip, 72, 64, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var bg = FreezeBrush(System.Windows.Media.Color.FromArgb(220, 22, 22, 28));
            DrawPipeStubs(dc, r, pen, 0.04, 0.18, 0.82, 0.96, 0.65);
            DrawButterfly(dc, r, pen, 0.18, 0.82, 0.42, 0.88, 0.65);
            double rad = Math.Min(r.Width, r.Height) * 0.13;
            dc.DrawEllipse(bg, pen, P(r, 0.50, 0.65), rad, rad);
            dc.DrawLine(pen, P(r, 0.50, 0.52), P(r, 0.50, 0.20));
            dc.DrawLine(pen, P(r, 0.50, 0.20), P(r, 0.72, 0.20));
        }));

        Register(new("zra_butterfly_valve", "Butterfly valve", "Butterfly", StampCategory.ZraKip, 64, 60, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var brush = Brush(c);
            DrawPipeStubs(dc, r, pen, 0.06, 0.26, 0.74, 0.94, 0.50);
            dc.DrawLine(pen, P(r, 0.26, 0.25), P(r, 0.26, 0.75));
            dc.DrawLine(pen, P(r, 0.74, 0.25), P(r, 0.74, 0.75));
            dc.DrawLine(pen, P(r, 0.34, 0.74), P(r, 0.66, 0.26));
            dc.DrawEllipse(brush, null, P(r, 0.50, 0.50), Math.Max(3.0, t * 1.15), Math.Max(3.0, t * 1.15));
        }));

        Register(new("zra_check_valve", "Check valve", "Check", StampCategory.ZraKip, 68, 52, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var brush = Brush(c);
            DrawPipeStubs(dc, r, pen, 0.05, 0.22, 0.78, 0.95, 0.50);
            // Заполненный треугольник направления потока вправо + вертикальный упор
            var tri = Poly(new[] { P(r, 0.22, 0.20), P(r, 0.74, 0.50), P(r, 0.22, 0.80) }, filled: true, closed: true);
            dc.DrawGeometry(brush, pen, tri);
            dc.DrawLine(pen, P(r, 0.78, 0.16), P(r, 0.78, 0.84));
        }));

        Register(new("zra_pneumatic_valve", "Control valve (pneumatic)", "Pneumatic", StampCategory.ZraKip, 72, 72, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            DrawPipeStubs(dc, r, pen, 0.04, 0.20, 0.80, 0.96, 0.70);
            DrawButterfly(dc, r, pen, 0.20, 0.80, 0.48, 0.92, 0.70);
            dc.DrawLine(pen, P(r, 0.50, 0.70), P(r, 0.50, 0.34));
            // Полукруг мембранного привода
            dc.DrawLine(pen, P(r, 0.28, 0.34), P(r, 0.72, 0.34));
            var arc = new StreamGeometry();
            using (var ctx = arc.Open())
            {
                ctx.BeginFigure(P(r, 0.28, 0.34), false, false);
                ctx.ArcTo(P(r, 0.72, 0.34), new System.Windows.Size(r.Width * 0.22, r.Height * 0.22), 0, false, SweepDirection.Clockwise, true, true);
            }
            arc.Freeze();
            dc.DrawGeometry(null, pen, arc);
        }));

        Register(new("zra_electric_valve", "Motor-operated valve (M)", "Motor (M)", StampCategory.ZraKip, 72, 74, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            DrawPipeStubs(dc, r, pen, 0.04, 0.20, 0.80, 0.96, 0.72);
            DrawButterfly(dc, r, pen, 0.20, 0.80, 0.50, 0.94, 0.72);
            dc.DrawLine(pen, P(r, 0.50, 0.72), P(r, 0.50, 0.40));
            var box = new Rect(P(r, 0.32, 0.08), P(r, 0.68, 0.40));
            dc.DrawRectangle(null, pen, box);
            DrawCenteredText(dc, "M", box, c, Math.Clamp(box.Height * 0.62, 9, 24));
        }));

        Register(new("zra_safety_valve", "Safety relief valve (PSV)", "PSV", StampCategory.ZraKip, 68, 72, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            // Угловой корпус
            dc.DrawLine(pen, P(r, 0.14, 0.68), P(r, 0.34, 0.68));
            dc.DrawLine(pen, P(r, 0.56, 0.86), P(r, 0.56, 0.96));
            var leftTri = Poly(new[] { P(r, 0.34, 0.48), P(r, 0.56, 0.68), P(r, 0.34, 0.88) }, false, true);
            var botTri = Poly(new[] { P(r, 0.36, 0.86), P(r, 0.76, 0.86), P(r, 0.56, 0.68) }, false, true);
            dc.DrawGeometry(null, pen, leftTri);
            dc.DrawGeometry(null, pen, botTri);
            // Шток + пружина сверху
            dc.DrawLine(pen, P(r, 0.56, 0.68), P(r, 0.56, 0.14));
            var spring = Poly(new[]
            {
                P(r, 0.42, 0.44), P(r, 0.70, 0.37),
                P(r, 0.42, 0.30), P(r, 0.70, 0.23),
                P(r, 0.42, 0.16), P(r, 0.70, 0.16)
            }, false, false);
            dc.DrawGeometry(null, pen, spring);
        }));

        Register(new("zra_threeway_valve", "3-way valve", "3-way", StampCategory.ZraKip, 70, 66, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            DrawPipeStubs(dc, r, pen, 0.04, 0.20, 0.80, 0.96, 0.36);
            DrawButterfly(dc, r, pen, 0.20, 0.80, 0.14, 0.58, 0.36);
            var botTri = Poly(new[] { P(r, 0.50, 0.36), P(r, 0.34, 0.76), P(r, 0.66, 0.76) }, false, true);
            dc.DrawGeometry(null, pen, botTri);
            dc.DrawLine(pen, P(r, 0.50, 0.76), P(r, 0.50, 0.94));
        }));

        Register(new("zra_blind_cap", "Blind flange / End cap", "Blind", StampCategory.ZraKip, 48, 52, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var thickPen = Pen(c, t * 1.45);
            dc.DrawLine(pen, P(r, 0.10, 0.50), P(r, 0.62, 0.50));
            dc.DrawLine(pen, P(r, 0.62, 0.22), P(r, 0.62, 0.78));
            dc.DrawLine(thickPen, P(r, 0.78, 0.18), P(r, 0.78, 0.82));
        }));

        Register(new("zra_spectacle_blind", "Spectacle blind", "Spectacle", StampCategory.ZraKip, 58, 72, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var brush = Brush(c);
            DrawPipeStubs(dc, r, pen, 0.06, 0.34, 0.66, 0.94, 0.70);
            double rad = Math.Min(r.Width, r.Height) * 0.16;
            dc.DrawEllipse(null, pen, P(r, 0.50, 0.26), rad, rad);
            dc.DrawEllipse(brush, pen, P(r, 0.50, 0.70), rad, rad);
            dc.DrawLine(pen, P(r, 0.50, 0.42), P(r, 0.50, 0.54));
        }));

        Register(new("zra_flange", "Flange connection", "Flange", StampCategory.ZraKip, 56, 48, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            dc.DrawLine(pen, P(r, 0.08, 0.50), P(r, 0.42, 0.50));
            dc.DrawLine(pen, P(r, 0.58, 0.50), P(r, 0.92, 0.50));
            dc.DrawLine(pen, P(r, 0.42, 0.16), P(r, 0.42, 0.84));
            dc.DrawLine(pen, P(r, 0.58, 0.16), P(r, 0.58, 0.84));
        }));

        Register(new("zra_filter", "Filter / Strainer", "Filter", StampCategory.ZraKip, 66, 56, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var dashPen = Pen(c, Math.Max(1.5, t * 0.85), dashed: true);
            DrawPipeStubs(dc, r, pen, 0.04, 0.22, 0.78, 0.96, 0.50);
            dc.DrawRectangle(null, pen, new Rect(P(r, 0.22, 0.20), P(r, 0.78, 0.80)));
            dc.DrawLine(dashPen, P(r, 0.34, 0.20), P(r, 0.66, 0.80));
            dc.DrawLine(dashPen, P(r, 0.66, 0.20), P(r, 0.34, 0.80));
        }));

        Register(new("zra_reducer", "Reducer", "Reducer", StampCategory.ZraKip, 66, 50, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            DrawPipeStubs(dc, r, pen, 0.04, 0.22, 0.78, 0.96, 0.50);
            var trap = Poly(new[] { P(r, 0.22, 0.16), P(r, 0.78, 0.34), P(r, 0.78, 0.66), P(r, 0.22, 0.84) }, false, true);
            dc.DrawGeometry(null, pen, trap);
        }));

        Register(new("zra_compensator", "Expansion joint", "Exp. joint", StampCategory.ZraKip, 68, 50, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            DrawPipeStubs(dc, r, pen, 0.04, 0.20, 0.80, 0.96, 0.50);
            dc.DrawLine(pen, P(r, 0.20, 0.20), P(r, 0.20, 0.80));
            dc.DrawLine(pen, P(r, 0.80, 0.20), P(r, 0.80, 0.80));
            var zig = Poly(new[]
            {
                P(r, 0.20, 0.24), P(r, 0.32, 0.76),
                P(r, 0.44, 0.24), P(r, 0.56, 0.76),
                P(r, 0.68, 0.24), P(r, 0.80, 0.76)
            }, false, false);
            dc.DrawGeometry(null, pen, zig);
        }));

        Register(new("zra_pump", "Centrifugal pump", "Pump", StampCategory.ZraKip, 66, 62, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var brush = Brush(c);
            double rad = Math.Min(r.Width, r.Height) * 0.33;
            var center = P(r, 0.46, 0.54);
            dc.DrawEllipse(null, pen, center, rad, rad);
            var tri = Poly(new[]
            {
                new System.Windows.Point(center.X - rad * 0.55, center.Y - rad * 0.62),
                new System.Windows.Point(center.X + rad * 0.72, center.Y),
                new System.Windows.Point(center.X - rad * 0.55, center.Y + rad * 0.62)
            }, false, true);
            dc.DrawGeometry(null, pen, tri);
            dc.DrawLine(pen, new System.Windows.Point(center.X, center.Y - rad), new System.Windows.Point(r.Right - r.Width * 0.06, center.Y - rad));
            dc.DrawLine(pen, P(r, 0.04, 0.54), new System.Windows.Point(center.X - rad, center.Y));
            _ = brush;
        }));

        Register(new("zra_heat_exchanger", "Heat exchanger", "Exchanger", StampCategory.ZraKip, 66, 62, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            double rad = Math.Min(r.Width, r.Height) * 0.36;
            var center = P(r, 0.50, 0.50);
            dc.DrawEllipse(null, pen, center, rad, rad);
            var zig = Poly(new[]
            {
                P(r, 0.06, 0.50), P(r, 0.24, 0.50),
                P(r, 0.38, 0.26), P(r, 0.62, 0.74),
                P(r, 0.76, 0.50), P(r, 0.94, 0.50)
            }, false, false);
            dc.DrawGeometry(null, pen, zig);
        }));

        Register(new("zra_vessel", "Vessel / Tank", "Vessel", StampCategory.ZraKip, 60, 74, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var body = new Rect(P(r, 0.20, 0.14), P(r, 0.80, 0.86));
            dc.DrawRoundedRectangle(null, pen, body, body.Width * 0.38, body.Width * 0.22);
            dc.DrawLine(pen, P(r, 0.26, 0.60), P(r, 0.74, 0.60));
        }));

        // КИПиА (с редактируемой маркировкой!)
        Register(new("kip_flowmeter", "Flow meter (double-click to edit tag)", "Flow FE", StampCategory.ZraKip, 62, 74,
            (dc, r, c, t) => DrawKipInstrument(dc, r, c, t),
            supportsEditableLabel: true,
            defaultLabel: "FE",
            labelAnchorNormalized: new System.Windows.Point(0.50, 0.38)));

        Register(new("kip_orifice", "Orifice plate", "Orifice", StampCategory.ZraKip, 64, 56, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            dc.DrawLine(pen, P(r, 0.04, 0.50), P(r, 0.96, 0.50));
            dc.DrawLine(pen, P(r, 0.44, 0.16), P(r, 0.44, 0.84));
            dc.DrawLine(pen, P(r, 0.56, 0.16), P(r, 0.56, 0.84));
            dc.DrawLine(pen, P(r, 0.38, 0.16), P(r, 0.62, 0.16));
        }));

        Register(new("kip_manometer", "Pressure gauge (double-click to edit tag)", "Press. PI", StampCategory.ZraKip, 62, 74,
            (dc, r, c, t) => DrawKipInstrument(dc, r, c, t),
            supportsEditableLabel: true,
            defaultLabel: "PI",
            labelAnchorNormalized: new System.Windows.Point(0.50, 0.38)));

        Register(new("kip_thermometer", "Temperature gauge (double-click to edit tag)", "Temp. TI", StampCategory.ZraKip, 62, 74,
            (dc, r, c, t) => DrawKipInstrument(dc, r, c, t),
            supportsEditableLabel: true,
            defaultLabel: "TI",
            labelAnchorNormalized: new System.Windows.Point(0.50, 0.38)));

        Register(new("kip_level", "Level gauge (double-click to edit tag)", "Level LI", StampCategory.ZraKip, 62, 74,
            (dc, r, c, t) => DrawKipInstrument(dc, r, c, t),
            supportsEditableLabel: true,
            defaultLabel: "LI",
            labelAnchorNormalized: new System.Windows.Point(0.50, 0.38)));

        // ==========================================
        // 2. Стрелки и указатели
        // ==========================================
        Register(new("arrow_block", "Wide block arrow (flow)", "Flow", StampCategory.Arrows, 84, 48, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var fill = FreezeBrush(System.Windows.Media.Color.FromArgb((byte)Math.Round(70.0 * c.A / 255.0), c.R, c.G, c.B));
            var geo = Poly(new[]
            {
                P(r, 0.06, 0.34), P(r, 0.56, 0.34), P(r, 0.56, 0.12),
                P(r, 0.94, 0.50),
                P(r, 0.56, 0.88), P(r, 0.56, 0.66), P(r, 0.06, 0.66)
            }, true, true);
            dc.DrawGeometry(fill, pen, geo);
        }));

        Register(new("arrow_double", "Double-headed arrow", "2-way", StampCategory.Arrows, 88, 42, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var brush = Brush(c);
            dc.DrawLine(pen, P(r, 0.16, 0.50), P(r, 0.84, 0.50));
            dc.DrawGeometry(brush, null, Poly(new[] { P(r, 0.04, 0.50), P(r, 0.24, 0.22), P(r, 0.24, 0.78) }, true, true));
            dc.DrawGeometry(brush, null, Poly(new[] { P(r, 0.96, 0.50), P(r, 0.76, 0.22), P(r, 0.76, 0.78) }, true, true));
        }));

        Register(new("arrow_dimension", "Dimension line", "Dimension", StampCategory.Arrows, 90, 44, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var brush = Brush(c);
            dc.DrawLine(pen, P(r, 0.06, 0.14), P(r, 0.06, 0.86));
            dc.DrawLine(pen, P(r, 0.94, 0.14), P(r, 0.94, 0.86));
            dc.DrawLine(pen, P(r, 0.16, 0.50), P(r, 0.84, 0.50));
            dc.DrawGeometry(brush, null, Poly(new[] { P(r, 0.06, 0.50), P(r, 0.24, 0.30), P(r, 0.24, 0.70) }, true, true));
            dc.DrawGeometry(brush, null, Poly(new[] { P(r, 0.94, 0.50), P(r, 0.76, 0.30), P(r, 0.76, 0.70) }, true, true));
        }));

        Register(new("arrow_curved", "Curved arc arrow", "Arc", StampCategory.Arrows, 78, 60, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var brush = Brush(c);
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(P(r, 0.10, 0.78), false, false);
                ctx.QuadraticBezierTo(P(r, 0.36, 0.08), P(r, 0.86, 0.38), true, true);
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
            dc.DrawGeometry(brush, null, Poly(new[] { P(r, 0.93, 0.44), P(r, 0.70, 0.48), P(r, 0.80, 0.22) }, true, true));
        }));

        Register(new("arrow_elbow", "90° elbow arrow", "Elbow 90°", StampCategory.Arrows, 74, 62, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var brush = Brush(c);
            dc.DrawLine(pen, P(r, 0.14, 0.16), P(r, 0.14, 0.72));
            dc.DrawLine(pen, P(r, 0.14, 0.72), P(r, 0.82, 0.72));
            dc.DrawGeometry(brush, null, Poly(new[] { P(r, 0.94, 0.72), P(r, 0.72, 0.52), P(r, 0.72, 0.92) }, true, true));
        }));

        Register(new("arrow_dashed", "Dashed arrow (signal / link)", "Dashed", StampCategory.Arrows, 84, 42, (dc, r, c, t) =>
        {
            var dashPen = Pen(c, t, dashed: true);
            var brush = Brush(c);
            dc.DrawLine(dashPen, P(r, 0.06, 0.50), P(r, 0.80, 0.50));
            dc.DrawGeometry(brush, null, Poly(new[] { P(r, 0.94, 0.50), P(r, 0.72, 0.24), P(r, 0.72, 0.76) }, true, true));
        }));

        // ==========================================
        // 3. Статусы и отметки
        // ==========================================
        Register(new("status_check", "Checkmark (OK / open)", "Check", StampCategory.Statuses, 52, 52, (dc, r, c, t) =>
        {
            var pen = Pen(c, t * 1.35);
            dc.DrawGeometry(null, pen, Poly(new[] { P(r, 0.16, 0.54), P(r, 0.42, 0.80), P(r, 0.86, 0.22) }, false, false));
        }));

        Register(new("status_cross", "Cross (issue / closed)", "Cross", StampCategory.Statuses, 50, 50, (dc, r, c, t) =>
        {
            var pen = Pen(c, t * 1.35);
            dc.DrawLine(pen, P(r, 0.20, 0.20), P(r, 0.80, 0.80));
            dc.DrawLine(pen, P(r, 0.80, 0.20), P(r, 0.20, 0.80));
        }));

        Register(new("status_warning", "Warning (!)", "Warning", StampCategory.Statuses, 58, 54, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var brush = Brush(c);
            dc.DrawGeometry(null, pen, Poly(new[] { P(r, 0.50, 0.12), P(r, 0.90, 0.86), P(r, 0.10, 0.86) }, false, true));
            dc.DrawLine(pen, P(r, 0.50, 0.36), P(r, 0.50, 0.62));
            dc.DrawEllipse(brush, null, P(r, 0.50, 0.74), Math.Max(2.0, t * 0.7), Math.Max(2.0, t * 0.7));
        }));

        Register(new("status_ban", "Prohibition sign", "Ban", StampCategory.Statuses, 54, 54, (dc, r, c, t) =>
        {
            var pen = Pen(c, t * 1.15);
            double rad = Math.Min(r.Width, r.Height) * 0.38;
            var center = P(r, 0.50, 0.50);
            dc.DrawEllipse(null, pen, center, rad, rad);
            dc.DrawLine(pen, P(r, 0.24, 0.24), P(r, 0.76, 0.76));
        }));

        Register(new("status_question", "Question (?)", "Question", StampCategory.Statuses, 48, 54, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            double rad = Math.Min(r.Width, r.Height) * 0.38;
            dc.DrawEllipse(null, pen, P(r, 0.50, 0.50), rad, rad);
            DrawCenteredText(dc, "?", r, c, Math.Clamp(r.Height * 0.52, 12, 34));
        }));

        Register(new("status_lightning", "Lightning (power / hazard)", "Hazard", StampCategory.Statuses, 48, 60, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var fill = FreezeBrush(System.Windows.Media.Color.FromArgb((byte)Math.Round(80.0 * c.A / 255.0), c.R, c.G, c.B));
            var bolt = Poly(new[]
            {
                P(r, 0.58, 0.08), P(r, 0.22, 0.52), P(r, 0.48, 0.52),
                P(r, 0.36, 0.92), P(r, 0.78, 0.44), P(r, 0.52, 0.44)
            }, true, true);
            dc.DrawGeometry(fill, pen, bolt);
        }));

        Register(new("status_star", "Star (important)", "Star", StampCategory.Statuses, 56, 56, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var fill = FreezeBrush(System.Windows.Media.Color.FromArgb((byte)Math.Round(65.0 * c.A / 255.0), c.R, c.G, c.B));
            var pts = new List<System.Windows.Point>();
            double cx = r.X + r.Width / 2.0, cy = r.Y + r.Height / 2.0;
            double outer = Math.Min(r.Width, r.Height) * 0.44;
            double inner = outer * 0.42;
            for (int i = 0; i < 10; i++)
            {
                double ang = -Math.PI / 2.0 + i * Math.PI / 5.0;
                double rad = (i % 2 == 0) ? outer : inner;
                pts.Add(new System.Windows.Point(cx + rad * Math.Cos(ang), cy + rad * Math.Sin(ang)));
            }
            dc.DrawGeometry(fill, pen, Poly(pts, true, true));
        }));

        Register(new("status_brace", "Curly brace { (grouping)", "Brace {", StampCategory.Statuses, 34, 84, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(P(r, 0.76, 0.08), false, false);
                ctx.QuadraticBezierTo(P(r, 0.44, 0.08), P(r, 0.44, 0.28), true, true);
                ctx.LineTo(P(r, 0.44, 0.42), true, true);
                ctx.QuadraticBezierTo(P(r, 0.44, 0.50), P(r, 0.20, 0.50), true, true);
                ctx.QuadraticBezierTo(P(r, 0.44, 0.50), P(r, 0.44, 0.58), true, true);
                ctx.LineTo(P(r, 0.44, 0.72), true, true);
                ctx.QuadraticBezierTo(P(r, 0.44, 0.92), P(r, 0.76, 0.92), true, true);
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
        }));

        // ==========================================
        // 4. Базовые фигуры
        // ==========================================
        Register(new("shape_triangle", "Triangle", "Triangle", StampCategory.Shapes, 64, 58, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            dc.DrawGeometry(null, pen, Poly(new[] { P(r, 0.50, 0.10), P(r, 0.90, 0.88), P(r, 0.10, 0.88) }, false, true));
        }));

        Register(new("shape_diamond", "Diamond", "Diamond", StampCategory.Shapes, 64, 64, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            dc.DrawGeometry(null, pen, Poly(new[] { P(r, 0.50, 0.08), P(r, 0.92, 0.50), P(r, 0.50, 0.92), P(r, 0.08, 0.50) }, false, true));
        }));

        Register(new("shape_hexagon", "Hexagon", "Hexagon", StampCategory.Shapes, 68, 60, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            dc.DrawGeometry(null, pen, Poly(new[]
            {
                P(r, 0.28, 0.12), P(r, 0.72, 0.12), P(r, 0.92, 0.50),
                P(r, 0.72, 0.88), P(r, 0.28, 0.88), P(r, 0.08, 0.50)
            }, false, true));
        }));

        Register(new("shape_roundrect", "Rounded rectangle", "Rounded", StampCategory.Shapes, 78, 54, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var rect = new Rect(P(r, 0.08, 0.14), P(r, 0.92, 0.86));
            dc.DrawRoundedRectangle(null, pen, rect, Math.Min(rect.Width, rect.Height) * 0.25, Math.Min(rect.Width, rect.Height) * 0.25);
        }));

        Register(new("shape_dashedrect", "Dashed zone / node", "Zone", StampCategory.Shapes, 82, 56, (dc, r, c, t) =>
        {
            var pen = Pen(c, t, dashed: true);
            var rect = new Rect(P(r, 0.08, 0.14), P(r, 0.92, 0.86));
            dc.DrawRoundedRectangle(null, pen, rect, 4, 4);
        }));

        Register(new("shape_cloud", "Callout cloud", "Cloud", StampCategory.Shapes, 82, 60, (dc, r, c, t) =>
        {
            var pen = Pen(c, t);
            var geo = Geometry.Parse("M 0.24,0.72 C 0.10,0.72 0.06,0.52 0.18,0.44 C 0.16,0.24 0.38,0.14 0.52,0.24 C 0.64,0.10 0.86,0.20 0.84,0.40 C 0.96,0.46 0.94,0.72 0.76,0.72 L 0.42,0.72 L 0.26,0.88 L 0.30,0.72 Z");
            var clone = geo.Clone();
            var group = new TransformGroup();
            group.Children.Add(new ScaleTransform(r.Width, r.Height));
            group.Children.Add(new TranslateTransform(r.X, r.Y));
            clone.Transform = group;
            clone.Freeze();
            dc.DrawGeometry(null, pen, clone);
        }));
    }

    private static void LoadCustomStamps()
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "FokusShot",
                "stamps");
            if (!Directory.Exists(dir)) return;

            foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
            {
                try
                {
                    string json = File.ReadAllText(file);
                    foreach (var def in ParseCustomStampsJson(json, file))
                        Register(def);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"Failed to load custom stamp file {file}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to scan custom stamps folder.", ex);
        }
    }

    internal static List<StampDefinition> ParseCustomStampsJson(string json, string sourceFile)
    {
        var result = new List<StampDefinition>();
        var items = json.TrimStart().StartsWith("[")
            ? JsonSerializer.Deserialize<List<CustomStampJson?>>(json)
            : new List<CustomStampJson?> { JsonSerializer.Deserialize<CustomStampJson>(json) };

        if (items is null) return result;
        foreach (var item in items)
        {
            if (item is null) continue;
            try
            {
                if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.PathData))
                    continue;
                var parsed = Geometry.Parse(item.PathData);
                parsed.Freeze();
                var geoBounds = parsed.Bounds;
                if (geoBounds.IsEmpty || geoBounds.Width <= 0 || geoBounds.Height <= 0)
                    continue;

                string name = string.IsNullOrWhiteSpace(item.Name) ? item.Id : item.Name;
                string shortName = string.IsNullOrWhiteSpace(item.ShortName) ? name : item.ShortName;
                double w = Math.Clamp(item.DefaultWidth, 24, 240);
                double h = Math.Clamp(item.DefaultHeight, 24, 240);
                bool hasLabel = !string.IsNullOrWhiteSpace(item.DefaultLabel);

                result.Add(new StampDefinition(
                    item.Id,
                    name,
                    shortName,
                    StampCategory.Custom,
                    w,
                    h,
                    (dc, r, c, t) =>
                    {
                        var pen = Pen(c, t);
                        var clone = parsed.Clone();
                        var tg = new TransformGroup();
                        tg.Children.Add(new TranslateTransform(-geoBounds.X, -geoBounds.Y));
                        double sx = (r.Width * 0.84) / geoBounds.Width;
                        double sy = (r.Height * 0.84) / geoBounds.Height;
                        double s = Math.Min(sx, sy);
                        tg.Children.Add(new ScaleTransform(s, s));
                        double dx = r.X + (r.Width - geoBounds.Width * s) / 2.0;
                        double dy = r.Y + (r.Height - geoBounds.Height * s) / 2.0;
                        tg.Children.Add(new TranslateTransform(dx, dy));
                        clone.Transform = tg;
                        clone.Freeze();
                        dc.DrawGeometry(null, pen, clone);
                    },
                    supportsEditableLabel: hasLabel,
                    defaultLabel: item.DefaultLabel ?? string.Empty));
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Failed to load custom stamp '{item.Id}' in {sourceFile}: {ex.Message}");
            }
        }
        return result;
    }

    public static BitmapSource CreatePreviewImage(StampDefinition def, System.Windows.Media.Color color, int size = 38)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            double aspect = def.DefaultWidth / Math.Max(1.0, def.DefaultHeight);
            double drawW = aspect >= 1.0 ? size - 6 : (size - 6) * aspect;
            double drawH = aspect >= 1.0 ? (size - 6) / aspect : size - 6;
            var rect = new Rect((size - drawW) / 2.0, (size - drawH) / 2.0, drawW, drawH);

            def.RenderGeometry(dc, rect, color, 2.0);
            if (def.SupportsEditableLabel && !string.IsNullOrWhiteSpace(def.DefaultLabel))
            {
                var pt = new System.Windows.Point(
                    rect.X + rect.Width * def.LabelAnchorNormalized.X,
                    rect.Y + rect.Height * def.LabelAnchorNormalized.Y);
                DrawCenteredTextAtPoint(dc, def.DefaultLabel, pt, color, 9.5);
            }
        }

        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    public static void DrawCenteredTextAtPoint(DrawingContext dc, string text, System.Windows.Point center, System.Windows.Media.Color color, double fontSize)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var typeface = new Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        var ft = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            typeface,
            Math.Clamp(fontSize, 8.0, 40.0),
            Brush(color),
            1.0);
        dc.DrawText(ft, new System.Windows.Point(center.X - ft.Width / 2.0, center.Y - ft.Height / 2.0));
    }

    private static void DrawKipInstrument(DrawingContext dc, Rect r, System.Windows.Media.Color c, double t)
    {
        var pen = Pen(c, t);
        double rad = Math.Min(r.Width, r.Height) * 0.30;
        var center = P(r, 0.50, 0.38);
        dc.DrawEllipse(null, pen, center, rad, rad);
        dc.DrawLine(pen, new System.Windows.Point(center.X, center.Y + rad), P(r, 0.50, 0.94));
        dc.DrawLine(pen, P(r, 0.30, 0.94), P(r, 0.70, 0.94));
    }

    private static void DrawPipeStubs(DrawingContext dc, Rect r, System.Windows.Media.Pen pen, double x1, double x2, double x3, double x4, double y)
    {
        dc.DrawLine(pen, P(r, x1, y), P(r, x2, y));
        dc.DrawLine(pen, P(r, x3, y), P(r, x4, y));
    }

    private static void DrawButterfly(DrawingContext dc, Rect r, System.Windows.Media.Pen pen, double left, double right, double top, double bottom, double midY)
    {
        var geo = Poly(new[]
        {
            P(r, left, top),
            P(r, right, bottom),
            P(r, right, top),
            P(r, left, bottom)
        }, false, true);
        _ = midY;
        dc.DrawGeometry(null, pen, geo);
    }

    private static void DrawCenteredText(DrawingContext dc, string text, Rect box, System.Windows.Media.Color color, double fontSize) =>
        DrawCenteredTextAtPoint(dc, text, new System.Windows.Point(box.X + box.Width / 2.0, box.Y + box.Height / 2.0), color, fontSize);

    private static System.Windows.Point P(Rect r, double nx, double ny) =>
        new(r.X + r.Width * nx, r.Y + r.Height * ny);

    private static StreamGeometry Poly(IReadOnlyList<System.Windows.Point> pts, bool filled, bool closed)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(pts[0], filled, closed);
            for (int i = 1; i < pts.Count; i++)
                ctx.LineTo(pts[i], true, true);
        }
        geo.Freeze();
        return geo;
    }

    private static SolidColorBrush Brush(System.Windows.Media.Color c) => FreezeBrush(c);

    private static SolidColorBrush FreezeBrush(System.Windows.Media.Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static System.Windows.Media.Pen Pen(System.Windows.Media.Color c, double thickness, bool dashed = false)
    {
        var pen = new System.Windows.Media.Pen(FreezeBrush(c), Math.Max(1.4, thickness))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        if (dashed)
            pen.DashStyle = new DashStyle(new[] { 3.0, 2.5 }, 0);
        pen.Freeze();
        return pen;
    }
}
