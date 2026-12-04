using System;
using System.IO;
using DukeApp.Core;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var root = @"D:\Somi\OneDrive\Documents\Deepseek Harness\Workspace\Vibe Coding\ZZZGG";
Environment.SetEnvironmentVariable("DUKE_ROOT", root);

var mat = GameCapture.Grab();
if (mat is null)
{
    Console.WriteLine("抓取失败: " + GameCapture.LastError);
    return;
}

Console.WriteLine($"抓到 {mat.Width}x{mat.Height}");
var outPath = Path.Combine(root, "tests", "game_capture.png");
OpenCvSharp.Cv2.ImWrite(outPath, mat);
Console.WriteLine("存图 " + outPath);

var mode = ModeDetector.Detect(mat);
Console.WriteLine("ModeDetector: " + (mode ?? "null"));
