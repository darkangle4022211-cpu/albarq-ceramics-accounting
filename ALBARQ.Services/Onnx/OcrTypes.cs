using System.Collections.Generic;
using SixLabors.ImageSharp;

namespace ALBARQ.Services.Onnx;

public enum OcrLanguage { Auto, English, Urdu }

/// <summary>One recognized text block with its bounding quadrilateral.</summary>
public sealed class OcrLine
{
    public PointF[] Box { get; set; } = System.Array.Empty<PointF>();
    public string Text { get; set; } = "";
    public float Confidence { get; set; }
    public OcrLanguage Language { get; set; } = OcrLanguage.Auto;
}

/// <summary>Full-page OCR result. FullText joins lines top-to-bottom with newlines.</summary>
public sealed class OcrPageResult
{
    public string FullText { get; set; } = "";
    public List<OcrLine> Lines { get; set; } = new();
    public float AverageConfidence =>
        Lines.Count == 0 ? 0 : Lines.Average(l => l.Confidence);
    public int LineCount => Lines.Count;
}

internal sealed class OcrBox
{
    public PointF[] Box { get; set; } = System.Array.Empty<PointF>();
    public float Confidence { get; set; }
}

internal sealed class OcrDetectResult
{
    public List<OcrBox> Boxes { get; set; } = new();
}
