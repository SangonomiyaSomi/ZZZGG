using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DukeApp.Services;
using OpenCvSharp;

namespace DukeApp.Core;

/// <summary>
/// 认格子里的白色剪影图标属于哪个类型。
/// 局内图标和「assets\types」里的图是同一套形状，只是颜色不同，所以用轮廓形状匹配（matchShapes）。
/// </summary>
public static class TypeRecognizer
{
    /// <summary>距离超过这个值宁可当作认不出。</summary>
    private const double MaxDistance = 0.35;

    /// <summary>轮廓面积占裁剪区的比例低于这个值，说明那块没图标（比如灰块）。</summary>
    private const double MinAreaRatio = 0.004;

    private const double Inset = 0.14;

    private static readonly IReadOnlyDictionary<string, Point[]> Templates = LoadTemplates();

    private static IReadOnlyDictionary<string, Point[]> LoadTemplates()
    {
        var result = new Dictionary<string, Point[]>();
        try
        {
            var dir = AppPaths.TypeIconDir;
            if (!Directory.Exists(dir)) return result;

            foreach (var file in Directory.GetFiles(dir, "*.png"))
            {
                using var img = Cv2.ImRead(file, ImreadModes.Unchanged);
                if (img.Empty()) continue;

                using var gray = img.Channels() == 4 ? ExtractAlpha(img) : ToGray(img);
                using var binary = new Mat();
                Cv2.Threshold(gray, binary, 100, 255, ThresholdTypes.Binary);
                Cv2.FindContours(binary, out Point[][] contours, out _,
                    RetrievalModes.External, ContourApproximationModes.ApproxSimple);
                if (contours.Length == 0) continue;

                var biggest = contours.OrderByDescending(c => Cv2.ContourArea(c)).First();
                result[Path.GetFileNameWithoutExtension(file)] = biggest;
            }
        }
        catch
        {
            // 模板加载失败就当作认不出类型
        }

        return result;
    }

    private static Mat ExtractAlpha(Mat bgra)
    {
        var alpha = new Mat();
        Cv2.ExtractChannel(bgra, alpha, 3);
        return alpha;
    }

    private static Mat ToGray(Mat bgr)
    {
        var gray = new Mat();
        Cv2.CvtColor(bgr, gray, ColorConversionCodes.BGR2GRAY);
        return gray;
    }

    /// <summary>返回 (类型名, 匹配距离)；认不出返回 null。</summary>
    public static (string Type, double Score)? Recognize(Mat bgr, Rect cell)
    {
        if (Templates.Count == 0) return null;

        var insetX = (int)(cell.Width * Inset);
        var insetY = (int)(cell.Height * Inset);
        var roi = new Rect(cell.X + insetX, cell.Y + insetY,
            cell.Width - 2 * insetX, cell.Height - 2 * insetY);
        roi = roi.Intersect(new Rect(0, 0, bgr.Cols, bgr.Rows));
        if (roi.Width < 8 || roi.Height < 8) return null;

        try
        {
            using var crop = new Mat(bgr, roi);
            using var gray = ToGray(crop);
            using var binary = new Mat();
            Cv2.Threshold(gray, binary, 120, 255, ThresholdTypes.Binary);
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new OpenCvSharp.Size(3, 3));
            Cv2.MorphologyEx(binary, binary, MorphTypes.Open, kernel);

            Cv2.FindContours(binary, out Point[][] contours, out _,
                RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            if (contours.Length == 0) return null;

            var shape = contours.OrderByDescending(c => Cv2.ContourArea(c)).First();
            var area = Cv2.ContourArea(shape);
            if (area < roi.Width * roi.Height * MinAreaRatio) return null;

            string? best = null;
            var bestDistance = double.MaxValue;
            foreach (var (name, template) in Templates)
            {
                var distance = Cv2.MatchShapes(shape, template, ShapeMatchModes.I1);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = name;
                }
            }

            return best is null || bestDistance > MaxDistance ? null : (best, bestDistance);
        }
        catch
        {
            return null;
        }
    }
}
