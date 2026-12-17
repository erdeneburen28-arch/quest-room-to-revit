// Turns the retrained AI model (ONNX from training/train.py) into the .sentis file the headset loads.
//
// Menu: Room to Revit > Convert AI model.  Or from a command line:
//   Unity.exe -batchmode -quit -projectPath quest -executeMethod RoomToRevit.EditorTools.AiModelConverter.Convert
//
// Same steps as Meta's Passthrough Camera sample (SentisModelEditorConverter): the raw YOLO output
// (1 x (4 + classes) x 8400: centre x/y, width, height, then one score per type) is turned into
// three outputs - box corners, best type, best score - which ObjectDetector.cs reads, and the
// weights are stored as 8-bit to keep the app small.
using Unity.InferenceEngine;
using UnityEditor;
using UnityEngine;

namespace RoomToRevit.EditorTools
{
    public static class AiModelConverter
    {
        const string Source = "Assets/RoomToRevit/AIModelSource/rooms_yolov9t.onnx";
        const string SourceClasses = "Assets/RoomToRevit/AIModelSource/yolo_classes.txt";
        const string Target = "Assets/RoomToRevit/Resources/AI/yolov9.sentis";
        const string TargetClasses = "Assets/RoomToRevit/Resources/AI/yolo_classes.txt";

        [MenuItem("Room to Revit/Convert AI model")]
        public static void Convert()
        {
            AssetDatabase.Refresh();
            var asset = AssetDatabase.LoadAssetAtPath<ModelAsset>(Source);
            if (asset == null) { Debug.LogError("AI model not found: " + Source); return; }
            var model = ModelLoader.Load(asset);

            var classes = AssetDatabase.LoadAssetAtPath<TextAsset>(SourceClasses);
            int classCount = classes != null ? classes.text.Trim().Split('\n').Length : 0;

            var graph = new FunctionalGraph();
            var input = graph.AddInput(model, 0);
            var centersToCorners = Functional.Constant(new TensorShape(4, 4), new[]
            {
                1, 0, 1, 0,
                0, 1, 0, 1,
                -0.5f, 0, 0.5f, 0,
                0, -0.5f, 0, 0.5f,
            });
            var output = Functional.Forward(model, input)[0];               // (1, 4 + classes, 8400)
            var boxCoords = output[0, ..4, ..].Transpose(0, 1);             // (8400, 4)
            var allScores = output[0, 4.., ..].Transpose(0, 1);             // (8400, classes)
            var scores = Functional.ReduceMax(allScores, 1);                // (8400)
            var classIds = Functional.ArgMax(allScores, 1);                 // (8400)
            var corners = Functional.MatMul(boxCoords, centersToCorners);   // (8400, 4)
            var final = graph.Compile(corners, classIds, scores);

            ModelQuantizer.QuantizeWeights(QuantizationType.Uint8, ref final);
            ModelWriter.Save(Target, final);
            if (classes != null) System.IO.File.WriteAllText(TargetClasses, classes.text);
            AssetDatabase.Refresh();
            Debug.Log($"AI model converted: {Target} ({classCount} types)");
        }
    }
}
