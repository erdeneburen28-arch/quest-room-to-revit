// Voice typing for the on-menu keyboard: record a few seconds from the headset microphone and turn it into text
// with Whisper tiny running on the headset (Unity Inference Engine). Works offline: nothing leaves the headset.
//
// Model files (from Unity's "inference-engine-whisper-tiny", MIT/Apache) live in Resources/Whisper:
//   logmel_spectrogram.onnx, encoder_model.onnx, decoder_model.onnx (imported by Unity as ModelAssets) and vocab.json.
// If they are missing the Voice button just says so.

using System;
using System.Collections.Generic;
using System.Text;
using Unity.InferenceEngine;
using UnityEngine;

namespace RoomToRevit
{
    public class VoiceTyper : MonoBehaviour
    {
        public enum State { Idle, Listening, Working }

        public const int MaxSeconds = 10;
        const int Rate = 16000;
        const int WhisperSamples = 30 * Rate;   // Whisper always looks at 30 s (padded with silence)
        const int MaxTokens = 40;               // a file name is short
        const int EndOfText = 50257, StartOfTranscript = 50258, English = 50259, TranscribeTask = 50359, NoTimestamps = 50363;

        public State Now { get; private set; } = State.Idle;
        /// <summary>Short line for the keyboard: "Listening...", "Typing...", or why it can't.</summary>
        public string Status { get; private set; } = "";
        public float ListenedSeconds => Now == State.Listening ? Time.time - _startTime : 0;

        private Worker _spectro, _encoder, _decoder, _argmax;
        private string[] _tokens;
        private Dictionary<char, byte> _byteOf;
        private bool _loaded, _failed;
        private AudioClip _clip;
        private string _mic;
        private float _startTime;
        private Action<string> _done;

        /// <summary>First press: start listening. Second press: stop and type what was said.</summary>
        public void Toggle(Action<string> done)
        {
            if (Now == State.Listening) { StopAndType(); return; }
            if (Now == State.Working) return;
            _done = done;
            StartListening();
        }

        public void Cancel()
        {
            if (Now == State.Listening) { Microphone.End(_mic); _clip = null; }
            _done = null;
            if (Now != State.Working) { Now = State.Idle; Status = ""; }
        }

        private void StartListening()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone))
            {
                UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Microphone);
                Status = "Allow the microphone, then press Voice again.";
                return;
            }
#endif
            if (Microphone.devices.Length == 0) { Status = "No microphone found."; return; }
            _mic = Microphone.devices[0];
            Microphone.GetDeviceCaps(_mic, out int minF, out int maxF);
            int freq = (minF == 0 && maxF == 0) ? Rate : Mathf.Clamp(Rate, minF, maxF);
            _clip = Microphone.Start(_mic, false, MaxSeconds, freq);
            if (_clip == null) { Status = "Microphone didn't start."; return; }
            _startTime = Time.time;
            Now = State.Listening;
            Status = "Listening... say the name, then press Stop.";
        }

        private void Update()
        {
            if (Now == State.Listening && Time.time - _startTime >= MaxSeconds - 0.1f) StopAndType();
        }

        private async void StopAndType()
        {
            int pos = Microphone.GetPosition(_mic);
            if (pos <= 0 && !Microphone.IsRecording(_mic)) pos = _clip.samples;
            Microphone.End(_mic);
            var clip = _clip; _clip = null;
            if (clip == null || pos < clip.frequency / 4) { Now = State.Idle; Status = "Didn't hear anything."; return; }

            Now = State.Working;
            Status = "Typing what you said...";
            string text = "";
            try
            {
                var raw = new float[pos * clip.channels];
                clip.GetData(raw, 0);
                var audio = ToMono16k(raw, clip.channels, clip.frequency);
                if (!Load()) { Now = State.Idle; return; }
                text = await Transcribe(audio);
                Status = text.Length > 0 ? "" : "Didn't catch that, try again.";
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                Status = "Voice typing failed: " + e.Message;
            }
            Now = State.Idle;
            var done = _done; _done = null;
            if (text.Length > 0) done?.Invoke(text);
        }

        private static float[] ToMono16k(float[] raw, int channels, int freq)
        {
            int n = raw.Length / channels;
            var mono = new float[n];
            for (int i = 0; i < n; i++)
            {
                float s = 0;
                for (int c = 0; c < channels; c++) s += raw[i * channels + c];
                mono[i] = s / channels;
            }
            if (freq == Rate) return mono;
            int m = (int)((long)n * Rate / freq);
            var outp = new float[m];
            for (int i = 0; i < m; i++)
            {
                float t = i * (float)freq / Rate;
                int a = Mathf.Min((int)t, n - 1), b = Mathf.Min(a + 1, n - 1);
                outp[i] = Mathf.Lerp(mono[a], mono[b], t - a);
            }
            return outp;
        }

        private bool Load()
        {
            if (_loaded) return true;
            if (_failed) { Status = "Voice typing is not available in this build."; return false; }
            try
            {
                var spectro = Resources.Load<ModelAsset>("Whisper/logmel_spectrogram");
                var encoder = Resources.Load<ModelAsset>("Whisper/encoder_model");
                var decoder = Resources.Load<ModelAsset>("Whisper/decoder_model");
                var vocab = Resources.Load<TextAsset>("Whisper/vocab");
                if (spectro == null || encoder == null || decoder == null || vocab == null)
                    throw new Exception("voice model files are missing from the app");

                var backend = SystemInfo.supportsComputeShaders ? BackendType.GPUCompute : BackendType.CPU;
                _spectro = new Worker(ModelLoader.Load(spectro), backend);
                _encoder = new Worker(ModelLoader.Load(encoder), backend);
                _decoder = new Worker(ModelLoader.Load(decoder), backend);

                // Pick the most likely next word piece on the GPU, so only a few numbers come back each step.
                var graph = new FunctionalGraph();
                var logits = graph.AddInput(DataType.Float, new DynamicTensorShape(1, -1, 51865));
                _argmax = new Worker(graph.Compile(Functional.ArgMax(logits, -1, false)), backend);

                _tokens = ParseVocab(vocab.text);
                _byteOf = ByteDecoder();
                _loaded = true;
                return true;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                _failed = true;
                Status = "Voice typing is not available: " + e.Message;
                return false;
            }
        }

        private async Awaitable<string> Transcribe(float[] audio)
        {
            var padded = new float[WhisperSamples];
            Array.Copy(audio, padded, Mathf.Min(audio.Length, WhisperSamples));

            using var input = new Tensor<float>(new TensorShape(1, WhisperSamples), padded);
            _spectro.Schedule(input);
            var mel = _spectro.PeekOutput() as Tensor<float>;
            _encoder.Schedule(mel);
            var encoded = _encoder.PeekOutput() as Tensor<float>;

            var ids = new List<int> { StartOfTranscript, English, TranscribeTask, NoTimestamps };
            var sb = new StringBuilder();
            for (int step = 0; step < MaxTokens; step++)
            {
                using var tokens = new Tensor<int>(new TensorShape(1, ids.Count), ids.ToArray());
                _decoder.SetInput("input_ids", tokens);
                _decoder.SetInput("encoder_hidden_states", encoded);
                _decoder.Schedule();
                var logits = _decoder.PeekOutput("logits") as Tensor<float>;
                _argmax.Schedule(logits);
                using var best = await (_argmax.PeekOutput() as Tensor<int>).ReadbackAndCloneAsync();
                int next = best[0, ids.Count - 1];
                if (next >= EndOfText) break; // end, or a special token
                ids.Add(next);
                if (next < _tokens.Length && _tokens[next] != null) sb.Append(_tokens[next]);
            }
            return DecodeBytes(sb.ToString()).Trim();
        }

        // ---- Whisper's word pieces are GPT-2 "byte level" text: map the characters back to bytes, then UTF-8.

        private string DecodeBytes(string pieces)
        {
            var bytes = new List<byte>(pieces.Length);
            foreach (char c in pieces)
                if (_byteOf.TryGetValue(c, out byte b)) bytes.Add(b);
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        private static Dictionary<char, byte> ByteDecoder()
        {
            var map = new Dictionary<char, byte>();
            int extra = 0;
            for (int b = 0; b < 256; b++)
            {
                bool printable = (b >= '!' && b <= '~') || (b >= 0xA1 && b <= 0xAC) || (b >= 0xAE && b <= 0xFF);
                char c = printable ? (char)b : (char)(256 + extra++);
                map[c] = (byte)b;
            }
            return map;
        }

        /// <summary>vocab.json is {"piece": id, ...}; a tiny reader so no JSON library is needed.</summary>
        private static string[] ParseVocab(string json)
        {
            var list = new List<KeyValuePair<string, int>>();
            int max = 0, i = 0;
            var key = new StringBuilder();
            while (i < json.Length)
            {
                int q = json.IndexOf('"', i);
                if (q < 0) break;
                key.Clear();
                i = q + 1;
                while (i < json.Length && json[i] != '"')
                {
                    char c = json[i++];
                    if (c != '\\') { key.Append(c); continue; }
                    char e = json[i++];
                    switch (e)
                    {
                        case 'u': key.Append((char)Convert.ToInt32(json.Substring(i, 4), 16)); i += 4; break;
                        case 'n': key.Append('\n'); break;
                        case 't': key.Append('\t'); break;
                        case 'r': key.Append('\r'); break;
                        case 'b': key.Append('\b'); break;
                        case 'f': key.Append('\f'); break;
                        default: key.Append(e); break;
                    }
                }
                i++; // closing quote
                int colon = json.IndexOf(':', i);
                if (colon < 0) break;
                int j = colon + 1;
                while (j < json.Length && char.IsWhiteSpace(json[j])) j++;
                int start = j;
                while (j < json.Length && char.IsDigit(json[j])) j++;
                if (j > start && int.TryParse(json.Substring(start, j - start), out int id))
                {
                    list.Add(new KeyValuePair<string, int>(key.ToString(), id));
                    max = Mathf.Max(max, id);
                }
                i = j;
            }
            var arr = new string[max + 1];
            foreach (var kv in list) arr[kv.Value] = kv.Key;
            return arr;
        }

        private void OnDestroy()
        {
            _spectro?.Dispose(); _encoder?.Dispose(); _decoder?.Dispose(); _argmax?.Dispose();
        }
    }
}
