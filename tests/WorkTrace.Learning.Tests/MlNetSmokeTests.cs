using Microsoft.ML;
using Microsoft.ML.Data;

namespace WorkTrace.Learning.Tests;

/// <summary>Proves that ML.NET restores, trains and predicts on this target framework.</summary>
public class MlNetSmokeTests
{
    private sealed class Row
    {
        public string Text { get; set; } = "";
        public string Label { get; set; } = "";
    }

    private sealed class Prediction
    {
        [ColumnName("PredictedLabel")]
        public string PredictedLabel { get; set; } = "";

        public float[] Score { get; set; } = [];
    }

    [Fact]
    public void TextClassifier_TrainsAndPredicts()
    {
        var ml = new MLContext(seed: 1);
        var rows = new List<Row>();
        for (var i = 0; i < 20; i++)
        {
            rows.Add(new Row { Text = $"rdp mstsc srv-acme-db{i:00} acme", Label = "acme" });
            rows.Add(new Row { Text = $"ssh putty root@globex-web{i:00} globex", Label = "globex" });
        }

        var data = ml.Data.LoadFromEnumerable(rows);
        var pipeline = ml.Transforms.Conversion.MapValueToKey("Label")
            .Append(ml.Transforms.Text.FeaturizeText("Features", nameof(Row.Text)))
            .Append(ml.MulticlassClassification.Trainers.SdcaMaximumEntropy())
            .Append(ml.Transforms.Conversion.MapKeyToValue("PredictedLabel"));

        var model = pipeline.Fit(data);
        var engine = ml.Model.CreatePredictionEngine<Row, Prediction>(model);

        var prediction = engine.Predict(new Row { Text = "rdp mstsc srv-acme-app77 acme" });

        Assert.Equal("acme", prediction.PredictedLabel);
        Assert.Equal(2, prediction.Score.Length);
        Assert.True(prediction.Score.Max() > 0.5f);
    }
}
