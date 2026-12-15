// Window where the user types tape-measured lengths. The model is then scaled to match them.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace RoomToRevit
{
    public class CalibrateForm : Form
    {
        private readonly DataGridView _grid = new DataGridView();
        private readonly TextBox _ceiling = new TextBox();
        private readonly Label _preview = new Label();
        private readonly RoomPlan _raw;
        public Calibration Result { get; private set; } = new Calibration();

        public CalibrateForm(RoomPlan raw, Calibration current)
        {
            _raw = raw;
            Text = "Tape measure: snap the model to real lengths";
            Width = 560; Height = 520;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 10);

            var help = new Label
            {
                Dock = DockStyle.Top, Height = 64, Padding = new Padding(8),
                Text = "Measure a few walls inside the room, corner to corner, in millimetres.\n" +
                       "Type them in the 'Measured' column. Leave the rest empty.",
            };

            _grid.Dock = DockStyle.Fill;
            _grid.AllowUserToAddRows = false;
            _grid.RowHeadersVisible = false;
            _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _grid.Columns.Add("wall", "Wall");
            _grid.Columns.Add("scan", "Scanned (mm)");
            _grid.Columns.Add("measured", "Measured (mm)");
            _grid.Columns[0].ReadOnly = true;
            _grid.Columns[1].ReadOnly = true;
            foreach (var w in raw.Walls)
                _grid.Rows.Add(w.Id, Math.Round(w.Length * 1000).ToString(CultureInfo.InvariantCulture), "");
            _grid.CellEndEdit += (s, e) => UpdatePreview();

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 130, Padding = new Padding(8) };
            var ceilLabel = new Label
            {
                Left = 8, Top = 10, Width = 330,
                Text = $"Ceiling height, scanned {Math.Round(raw.CeilingHeight * 1000)} mm. Measured (mm):",
            };
            _ceiling.Left = 340; _ceiling.Top = 7; _ceiling.Width = 120;
            _ceiling.TextChanged += (s, e) => UpdatePreview();
            _preview.Left = 8; _preview.Top = 42; _preview.Width = 520; _preview.Height = 40;
            var ok = new Button { Text = "Apply", Left = 330, Top = 86, Width = 90, DialogResult = DialogResult.None };
            var cancel = new Button { Text = "Cancel", Left = 430, Top = 86, Width = 90, DialogResult = DialogResult.Cancel };
            var reset = new Button { Text = "Reset to scan", Left = 8, Top = 86, Width = 130 };
            ok.Click += (s, e) => { Result = Compute(); DialogResult = DialogResult.OK; Close(); };
            reset.Click += (s, e) => { Result = new Calibration(); DialogResult = DialogResult.OK; Close(); };
            bottom.Controls.AddRange(new Control[] { ceilLabel, _ceiling, _preview, ok, cancel, reset });
            AcceptButton = ok; CancelButton = cancel;

            Controls.Add(_grid);
            Controls.Add(help);
            Controls.Add(bottom);
            UpdatePreview();
            if (!current.IsIdentity)
                _preview.Text += $"\nCurrently applied: x{current.ScaleXY:0.000} across, x{current.ScaleZ:0.000} up.";
        }

        private void UpdatePreview()
        {
            var c = Compute();
            _preview.Text = $"Correction: x{c.ScaleXY:0.000} across, x{c.ScaleZ:0.000} up.";
        }

        private Calibration Compute()
        {
            var ratios = new List<double>();
            for (int i = 0; i < _grid.Rows.Count && i < _raw.Walls.Count; i++)
            {
                var v = _grid.Rows[i].Cells[2].Value?.ToString();
                if (TryMm(v, out double mm) && _raw.Walls[i].Length > 0.1)
                    ratios.Add(mm / 1000.0 / _raw.Walls[i].Length);
            }
            var cal = new Calibration();
            // Ignore obvious typos (more than 20% off) so one bad number can't wreck the model.
            var good = ratios.Where(r => r > 0.8 && r < 1.2).ToList();
            if (good.Count > 0) cal.ScaleXY = Median(good);
            if (TryMm(_ceiling.Text, out double ceil) && _raw.CeilingHeight > 0.5)
            {
                double r = ceil / 1000.0 / _raw.CeilingHeight;
                if (r > 0.8 && r < 1.2) cal.ScaleZ = r;
            }
            return cal;
        }

        private static bool TryMm(string s, out double mm)
        {
            mm = 0;
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim().Replace(',', '.');
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out mm) && mm > 0;
        }

        private static double Median(List<double> v)
        {
            v.Sort();
            int n = v.Count;
            return n % 2 == 1 ? v[n / 2] : (v[n / 2 - 1] + v[n / 2]) / 2;
        }
    }
}
