// Standalone build-time reader. Preserve the original MotionPattern.Parse normalization.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Fusion
{
    internal sealed class MotionPattern
    {
        public readonly double[] Time, X, Y;

        public MotionPattern(double[] time, double[] x, double[] y)
        {
            Time = time;
            X = x;
            Y = y;
        }

        public double Duration { get { return Time.Length == 0 ? 0 : Time[Time.Length - 1]; } }

        private static readonly Regex Object = new Regex(@"\{[^{}]*\}", RegexOptions.Singleline);
        private static readonly Regex Field = new Regex(
            "\"(timestamp|delta_x|delta_y|t|dx|dy|x|y)\"\\s*:\\s*(-?(?:\\d+\\.?\\d*|\\.\\d+)(?:[eE][-+]?\\d+)?)");
        private static readonly Regex Triple = new Regex(
            "\\[\\s*(-?[\\d.eE+-]+)\\s*,\\s*(-?[\\d.eE+-]+)\\s*,\\s*(-?[\\d.eE+-]+)\\s*\\]");

        public static MotionPattern Parse(string text)
        {
            if (String.IsNullOrEmpty(text)) return null;
            Match data = Regex.Match(text, "\"data\"\\s*:", RegexOptions.Singleline);
            string body = data.Success ? text.Substring(data.Index + data.Length) : text;
            List<double> ts = new List<double>();
            List<double> dxs = new List<double>(), dys = new List<double>();
            foreach (Match obj in Object.Matches(body))
            {
                double t = Double.NaN, dx = Double.NaN, dy = Double.NaN;
                foreach (Match f in Field.Matches(obj.Value))
                {
                    double v;
                    if (!Double.TryParse(f.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                        continue;
                    string key = f.Groups[1].Value;
                    if (key == "timestamp" || key == "t") t = v;
                    else if (key == "delta_x" || key == "dx" || key == "x") dx = v;
                    else if (key == "delta_y" || key == "dy" || key == "y") dy = v;
                }
                if (!Double.IsNaN(t) && !Double.IsNaN(dx) && !Double.IsNaN(dy))
                {
                    ts.Add(t);
                    dxs.Add(dx);
                    dys.Add(dy);
                }
            }
            if (ts.Count == 0)
            {
                foreach (Match m in Triple.Matches(body))
                {
                    double a, b, c;
                    if (Double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out a) &&
                        Double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out b) &&
                        Double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out c))
                    {
                        ts.Add(a);
                        dxs.Add(b);
                        dys.Add(c);
                    }
                }
            }
            if (ts.Count == 0) return null;
            int[] order = new int[ts.Count];
            for (int i = 0; i < order.Length; ++i) order[i] = i;
            double[] keys = ts.ToArray();
            Array.Sort(keys, order);
            double unit = keys[keys.Length - 1] <= 20 ? 1000.0 : 1.0;
            double t0 = keys[0] * unit;
            List<double> time = new List<double>();
            List<double> cx = new List<double>(), cy = new List<double>();
            double sx = 0, sy = 0, last = -1;
            for (int k = 0; k < order.Length; ++k)
            {
                int i = order[k];
                double t = ts[i] * unit - t0;
                if (t > 60000) t = 60000;
                if (t <= last) t = last + 0.001;
                last = t;
                sx += dxs[i];
                sy += dys[i];
                time.Add(t);
                cx.Add(sx);
                cy.Add(sy);
            }
            if (time[0] > 0)
            {
                time.Insert(0, 0);
                cx.Insert(0, 0);
                cy.Insert(0, 0);
            }
            return new MotionPattern(time.ToArray(), cx.ToArray(), cy.ToArray());
        }
    }
}
