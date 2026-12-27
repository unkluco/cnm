using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Unity.InferenceEngine;
using UnityEngine;
using UnityEngine.Rendering;

namespace LightSouls.Combat.Runes
{
    public enum RuneRecognitionStatus { Accepted, TooShort, BelowThreshold, Ambiguous, Unsupported, Busy, Unavailable }
    public enum RuneBackend { Auto, Cpu, Gpu }

    public static class RuneRecognitionDefaults
    {
        public const float FlexibleThreshold=.80f,StrictThreshold=.90f,Margin=.05f;
        public const bool DefaultFlexible=true;
        public const float GameplayThreshold=FlexibleThreshold;
    }

    public readonly struct RuneMatch
    {
        public readonly RuneRecognitionStatus Status;
        public readonly RuneGlyph Glyph;
        public readonly float Score, Gap, Milliseconds;
        public bool Accepted=>Status==RuneRecognitionStatus.Accepted;
        public RuneMatch(RuneRecognitionStatus status,RuneGlyph glyph=default,float score=0,float gap=0,float milliseconds=0)
        {Status=status;Glyph=glyph;Score=score;Gap=gap;Milliseconds=milliseconds;}
    }

    public readonly struct RuneV2RecognitionOptions
    {
        public readonly bool EnableGeometricPrefilter;
        public readonly float MaxGeometricDistance;
        public readonly RuneOpenSetOptions OpenSet;

        public RuneV2RecognitionOptions(bool enableGeometricPrefilter,float maxGeometricDistance,RuneOpenSetOptions openSet)
        {
            EnableGeometricPrefilter=enableGeometricPrefilter;
            MaxGeometricDistance=maxGeometricDistance;
            OpenSet=openSet;
        }

        public static RuneV2RecognitionOptions Default=>new RuneV2RecognitionOptions(false,0.135f,RuneOpenSetOptions.Default);
    }

    [Serializable]
    public sealed class RuneModelInfo
    {
        public int formatVersion,inputSize,embeddingSize,referenceCount,modelBytes;
        public string modelName,mergedSha256,onnxSha256,referenceSha256;
        public string[] labels;
        public float gameplayThreshold=RuneRecognitionDefaults.GameplayThreshold,gameplayMargin=RuneRecognitionDefaults.Margin,
            calibratedThreshold=RuneRecognitionDefaults.FlexibleThreshold,calibratedMargin=RuneRecognitionDefaults.Margin;
    }

    /// <summary>Bank contains only normalized reference vectors, no player drawing coordinates.</summary>
    public sealed class RuneReferenceBank
    {
        public const int Dimension=192,AllMask=(1<<RuneGlyphs.Count)-1;
        private readonly float[] vectors;
        public readonly int PerGlyph;

        public RuneReferenceBank(byte[] bytes)
        {
            using var stream=new MemoryStream(bytes,false);
            using var reader=new BinaryReader(stream);
            if(new string(reader.ReadChars(4))!="LSRU"||reader.ReadInt32()!=1||reader.ReadInt32()!=RuneGlyphs.Count)
                throw new InvalidDataException("Invalid rune reference header");
            PerGlyph=reader.ReadInt32();int dimension=reader.ReadInt32();
            if(PerGlyph!=10||dimension!=Dimension||stream.Length!=20L+RuneGlyphs.Count*PerGlyph*Dimension*4L)
                throw new InvalidDataException("Invalid rune reference dimensions");
            vectors=new float[RuneGlyphs.Count*PerGlyph*Dimension];
            for(int i=0;i<vectors.Length;i++)vectors[i]=reader.ReadSingle();
            for(int i=0;i<vectors.Length;i+=Dimension)
            {
                double norm=0;for(int j=0;j<Dimension;j++){float v=vectors[i+j];if(float.IsNaN(v)||float.IsInfinity(v))throw new InvalidDataException("Non-finite vector");norm+=v*v;}
                if(Math.Abs(norm-1)>.005)throw new InvalidDataException("Unnormalized rune reference vector");
            }
        }

        public static int Mask(IReadOnlyList<RuneSkill> kit)
        {
            if(kit==null)return AllMask;
            int mask=0;foreach(var skill in kit)mask|=1<<(int)skill.Glyph;return mask;
        }

        public static bool TryNormalize(float[] embedding, out float[] normalized)
        {
            normalized = null;
            if (embedding == null || embedding.Length != Dimension)
            {
                return false;
            }

            double sum = 0.0;
            for (int i = 0; i < Dimension; i++)
            {
                float x = embedding[i];
                if (float.IsNaN(x) || float.IsInfinity(x))
                {
                    return false;
                }
                sum += (double)x * x;
            }

            if (sum <= PersonalSigilEnrollment.NormEpsilonSq)
            {
                return false;
            }

            double inv = 1.0 / Math.Sqrt(sum);
            normalized = new float[Dimension];
            for (int i = 0; i < Dimension; i++)
            {
                normalized[i] = (float)(embedding[i] * inv);
            }
            return true;
        }

        public static float CosineNormalized(float[] a, float[] b)
        {
            if (a == null || b == null || a.Length != Dimension || b.Length != Dimension)
            {
                return -2f;
            }

            double dot = 0.0;
            for (int i = 0; i < Dimension; i++)
            {
                dot += (double)a[i] * b[i];
            }

            return Mathf.Clamp((float)dot, -1f, 1f);
        }

        public float MaxSimilarity(float[] normalizedEmbedding, out RuneGlyph closestGlyph)
        {
            closestGlyph = default;
            if (!TryNormalize(normalizedEmbedding, out float[] unit))
            {
                return -2f;
            }

            float best = -2f;
            int bestIndex = -1;
            for (int glyph = 0; glyph < RuneGlyphs.Count; glyph++)
            {
                float high = -2f;
                for (int refIndex = 0; refIndex < PerGlyph; refIndex++)
                {
                    int start = (glyph * PerGlyph + refIndex) * Dimension;
                    double dot = 0.0;
                    for (int d = 0; d < Dimension; d++)
                    {
                        dot += (double)unit[d] * vectors[start + d];
                    }
                    float sim = Mathf.Clamp((float)dot, -1f, 1f);
                    if (sim > high)
                    {
                        high = sim;
                    }
                }
                if (high > best)
                {
                    best = high;
                    bestIndex = glyph;
                }
            }

            if (bestIndex >= 0)
            {
                closestGlyph = (RuneGlyph)bestIndex;
            }
            return best;
        }

        public RuneMatch Match(float[] embedding,int allowedMask,float threshold,float margin,float milliseconds=0)
        {
            if(embedding==null||embedding.Length!=Dimension)return new RuneMatch(RuneRecognitionStatus.Unavailable);
            double sum=0;
            foreach(float x in embedding){if(float.IsNaN(x)||float.IsInfinity(x))return new RuneMatch(RuneRecognitionStatus.Unavailable);sum+=x*x;}
            if(sum<=1e-12)return new RuneMatch(RuneRecognitionStatus.Unavailable);
            float inverse=(float)(1/Math.Sqrt(sum)),best=-2,second=-2;int index=-1;
            // Calculate the GLOBAL winner, then gate it against the equipped
            // runes. Drawing a valid but unequipped rune must not cast its nearest
            // available alternative, even if that alternative scores highly.
            for(int glyph=0;glyph<RuneGlyphs.Count;glyph++)
            {
                float high=-2;
                for(int refIndex=0;refIndex<PerGlyph;refIndex++)
                {
                    int start=(glyph*PerGlyph+refIndex)*Dimension;float dot=0;
                    for(int d=0;d<Dimension;d++)dot+=embedding[d]*vectors[start+d];
                    high=Mathf.Max(high,Mathf.Clamp(dot*inverse,-1,1));
                }
                if(high>best){second=best;best=high;index=glyph;}
                else if(high>second)second=high;
            }
            float gap=best-second;
            RuneRecognitionStatus status=best<threshold?RuneRecognitionStatus.BelowThreshold:
                gap<margin?RuneRecognitionStatus.Ambiguous:
                (allowedMask&(1<<index))==0?RuneRecognitionStatus.Unsupported:RuneRecognitionStatus.Accepted;
            return new RuneMatch(status,(RuneGlyph)index,best,gap,milliseconds);
        }
    }

    /// <summary>
    /// Uses the actual exported LoRA-merged ONNX. No heuristic/fallback gesture
    /// classifier. One request at a time; async readback allows gameplay to
    /// continue while the model executes. CPU fallback only changes backend.
    /// </summary>
    public sealed class RuneClassifier:IDisposable
    {
        private readonly RuneRasterizer raster=new RuneRasterizer();
        private Model model;
        private Worker worker;
        private bool busy,disposeRequested;
        public RuneReferenceBank References{get;}
        public RuneModelInfo Info{get;}
        public bool Busy=>busy;
        public RuneBackend Backend{get;private set;}
        public bool IsFloat16Quantized{get;private set;}

        public RuneClassifier(RuneBackend backend=RuneBackend.Auto):this(backend,false){}

        public RuneClassifier(RuneBackend backend,bool quantizeWeightsFloat16)
        {
            var asset=Resources.Load<ModelAsset>("RuneCasting/ViTTinyRune");
            var bank=Resources.Load<TextAsset>("RuneCasting/RuneReferences");
            var info=Resources.Load<TextAsset>("RuneCasting/RuneModelInfo");
            if(asset==null||bank==null||info==null)throw new InvalidDataException("Rune model assets are missing");
            Info=JsonUtility.FromJson<RuneModelInfo>(info.text);
            if(Info==null||Info.formatVersion!=1||Info.inputSize!=224||Info.embeddingSize!=192||Info.referenceCount!=120||
                Info.labels==null||Info.labels.Length!=RuneGlyphs.Count)throw new InvalidDataException("Rune model metadata mismatch");
            for(int i=0;i<RuneGlyphs.Count;i++)if(Info.labels[i]!=RuneGlyphs.Id((RuneGlyph)i))throw new InvalidDataException("Rune label order mismatch");
            References=new RuneReferenceBank(bank.bytes);
            model=ModelLoader.Load(asset);
            if(quantizeWeightsFloat16)
            {
                ModelQuantizer.QuantizeWeights(QuantizationType.Float16,ref model);
                using var ms=new MemoryStream(12*1024*1024);
                ModelWriter.Save(ms,model);
                ms.Position=0;
                model=ModelLoader.Load(ms);
                IsFloat16Quantized=true;
            }
            bool canGpu=SystemInfo.supportsComputeShaders&&SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Null;
            // Burst CPU has lower warmed latency and much less shader warm-up
            // on our desktop Unity runner. Mobile uses compute where available;
            // explicit backends remain available for device validation.
            Backend=backend==RuneBackend.Auto?(canGpu&&Application.isMobilePlatform?RuneBackend.Gpu:RuneBackend.Cpu):backend;
            if(Backend==RuneBackend.Gpu&&!canGpu)Backend=RuneBackend.Cpu;
            worker=new Worker(model,Backend==RuneBackend.Gpu?BackendType.GPUCompute:BackendType.CPU);
            if(Backend==RuneBackend.Cpu)model=null;
        }

        public RuneMatch RecognizeSync(IReadOnlyList<Vector2> points,int mask=RuneReferenceBank.AllMask,
            float threshold=RuneRecognitionDefaults.GameplayThreshold,float margin=RuneRecognitionDefaults.Margin)
        {
            if(busy||disposeRequested||worker==null)return new RuneMatch(RuneRecognitionStatus.Busy);
            if(!raster.TryRender(points,out var input))return new RuneMatch(RuneRecognitionStatus.TooShort);
            var watch=Stopwatch.StartNew();
            return References.Match(EncodeSync(input),mask,threshold,margin,(float)watch.Elapsed.TotalMilliseconds);
        }

        public float[] EncodeSync(float[] normalizedInput)
        {
            using var input=new Tensor<float>(new TensorShape(1,3,224,224),normalizedInput);
            worker.Schedule(input);
            var output=worker.PeekOutput() as Tensor<float>;
            if(output==null)throw new InvalidDataException("Rune model returned no float embedding");
            using var cpu=output.ReadbackAndClone();
            return cpu.DownloadToArray();
        }

        public async Awaitable<RuneMatch> RecognizeAsync(IReadOnlyList<Vector2> points,int mask,float threshold,float margin)
        {
            if(busy||disposeRequested||worker==null)return new RuneMatch(RuneRecognitionStatus.Busy);
            if(!raster.TryRender(points,out var normalizedInput))return new RuneMatch(RuneRecognitionStatus.TooShort);
            busy=true;var watch=Stopwatch.StartNew();
            try
            {
                try{return await EncodeAndMatch(normalizedInput,mask,threshold,margin,watch);}
                catch(Exception ex) when(Backend==RuneBackend.Gpu&&!disposeRequested)
                {
                    UnityEngine.Debug.LogWarning("Rune GPU backend unavailable; switching to CPU: "+ex.Message);
                    worker.Dispose();Backend=RuneBackend.Cpu;worker=new Worker(model,BackendType.CPU);model=null;
                    return await EncodeAndMatch(normalizedInput,mask,threshold,margin,watch);
                }
            }
            catch(Exception ex){UnityEngine.Debug.LogWarning("Rune inference failed: "+ex.Message);return new RuneMatch(RuneRecognitionStatus.Unavailable);}
            finally
            {
                busy=false;
                if(disposeRequested){worker?.Dispose();worker=null;}
            }
        }

        public RuneMatch RecognizeSyncWithPrefilter(IReadOnlyList<Vector2> points,int mask,
            RuneV2RecognitionOptions options,RuneOpenSetProfile profile=null)
        {
            if(busy||disposeRequested||worker==null)return new RuneMatch(RuneRecognitionStatus.Busy);
            if(!RuneRasterizer.IsValid(points))return new RuneMatch(RuneRecognitionStatus.TooShort);
            if(options.EnableGeometricPrefilter)
            {
                GeometricRuneCandidate candidate=RuneGeometricPrefilter.Evaluate(points,options.MaxGeometricDistance);
                if(!candidate.Passed)return new RuneMatch(RuneRecognitionStatus.BelowThreshold);
            }
            if(!raster.TryRender(points,out var input))return new RuneMatch(RuneRecognitionStatus.TooShort);
            var watch=Stopwatch.StartNew();
            return ScoreEmbedding(EncodeSync(input),mask,options,profile,(float)watch.Elapsed.TotalMilliseconds);
        }

        public async Awaitable<RuneMatch> RecognizeAsyncWithPrefilter(IReadOnlyList<Vector2> points,int mask,
            RuneV2RecognitionOptions options,RuneOpenSetProfile profile=null)
        {
            if(busy||disposeRequested||worker==null)return new RuneMatch(RuneRecognitionStatus.Busy);
            if(!RuneRasterizer.IsValid(points))return new RuneMatch(RuneRecognitionStatus.TooShort);
            if(options.EnableGeometricPrefilter)
            {
                GeometricRuneCandidate candidate=RuneGeometricPrefilter.Evaluate(points,options.MaxGeometricDistance);
                if(!candidate.Passed)return new RuneMatch(RuneRecognitionStatus.BelowThreshold);
            }
            if(!raster.TryRender(points,out var normalizedInput))return new RuneMatch(RuneRecognitionStatus.TooShort);
            busy=true;var watch=Stopwatch.StartNew();
            try
            {
                try{return await EncodeAndScoreAsync(normalizedInput,mask,options,profile,watch);}
                catch(Exception ex) when(Backend==RuneBackend.Gpu&&!disposeRequested)
                {
                    UnityEngine.Debug.LogWarning("Rune GPU backend unavailable; switching to CPU: "+ex.Message);
                    worker.Dispose();Backend=RuneBackend.Cpu;worker=new Worker(model,BackendType.CPU);model=null;
                    return await EncodeAndScoreAsync(normalizedInput,mask,options,profile,watch);
                }
            }
            catch(Exception ex){UnityEngine.Debug.LogWarning("Rune inference failed: "+ex.Message);return new RuneMatch(RuneRecognitionStatus.Unavailable);}
            finally
            {
                busy=false;
                if(disposeRequested){worker?.Dispose();worker=null;}
            }
        }

        public bool TryExtractEmbeddingSync(IReadOnlyList<Vector2> points, out float[] normalizedEmbedding, out float milliseconds)
        {
            normalizedEmbedding = null;
            milliseconds = 0f;
            if (busy || disposeRequested || worker == null) return false;
            if (!raster.TryRender(points, out var input)) return false;
            var watch = Stopwatch.StartNew();
            float[] raw = EncodeSync(input);
            milliseconds = (float)watch.Elapsed.TotalMilliseconds;
            return RuneReferenceBank.TryNormalize(raw, out normalizedEmbedding);
        }

        public async Awaitable<(bool ok, float[] embedding, float milliseconds)> TryExtractEmbeddingAsync(IReadOnlyList<Vector2> points)
        {
            if (busy || disposeRequested || worker == null) return (false, null, 0f);
            if (!raster.TryRender(points, out var normalizedInput)) return (false, null, 0f);
            busy = true;
            var watch = Stopwatch.StartNew();
            try
            {
                try
                {
                    float[] raw = await EncodeAsync(normalizedInput);
                    bool ok = RuneReferenceBank.TryNormalize(raw, out float[] unit);
                    return (ok, unit, (float)watch.Elapsed.TotalMilliseconds);
                }
                catch (Exception ex) when (Backend == RuneBackend.Gpu && !disposeRequested)
                {
                    UnityEngine.Debug.LogWarning("Rune GPU backend unavailable; switching to CPU: " + ex.Message);
                    worker.Dispose();
                    Backend = RuneBackend.Cpu;
                    worker = new Worker(model, BackendType.CPU);
                    model = null;
                    float[] raw = await EncodeAsync(normalizedInput);
                    bool ok = RuneReferenceBank.TryNormalize(raw, out float[] unit);
                    return (ok, unit, (float)watch.Elapsed.TotalMilliseconds);
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("Rune embedding extraction failed: " + ex.Message);
                return (false, null, (float)watch.Elapsed.TotalMilliseconds);
            }
            finally
            {
                busy = false;
                if (disposeRequested) { worker?.Dispose(); worker = null; }
            }
        }

        public PersonalSigilMatchResult MatchOrPersonalSigil(
            float[] normalizedEmbedding,
            int allowedMask,
            float threshold,
            float margin,
            PersonalSigilRecord personalSigil,
            float personalThreshold = PersonalSigilEnrollment.RuntimeMatchThreshold,
            float milliseconds = 0f)
        {
            RuneMatch canonical = References.Match(normalizedEmbedding, allowedMask, threshold, margin, milliseconds);
            if (canonical.Accepted ||
                canonical.Status == RuneRecognitionStatus.Unsupported ||
                canonical.Status == RuneRecognitionStatus.Unavailable)
            {
                return new PersonalSigilMatchResult(canonical, false, 0f, null);
            }

            if (personalSigil != null && personalSigil.IsValid &&
                RuneReferenceBank.TryNormalize(normalizedEmbedding, out float[] unit))
            {
                float personalScore = RuneReferenceBank.CosineNormalized(unit, personalSigil.centroid);
                if (personalScore >= personalThreshold)
                {
                    return new PersonalSigilMatchResult(canonical, true, personalScore, personalSigil);
                }
                return new PersonalSigilMatchResult(canonical, false, personalScore, null);
            }

            return new PersonalSigilMatchResult(canonical, false, 0f, null);
        }

        public PersonalSigilMatchResult RecognizeSyncWithPersonalSigil(
            IReadOnlyList<Vector2> points,
            int allowedMask,
            float threshold,
            float margin,
            PersonalSigilRecord personalSigil,
            float personalThreshold = PersonalSigilEnrollment.RuntimeMatchThreshold)
        {
            if (busy || disposeRequested || worker == null)
                return new PersonalSigilMatchResult(new RuneMatch(RuneRecognitionStatus.Busy), false, 0f, null);
            if (!TryExtractEmbeddingSync(points, out float[] unit, out float ms))
                return new PersonalSigilMatchResult(new RuneMatch(RuneRecognitionStatus.TooShort), false, 0f, null);
            return MatchOrPersonalSigil(unit, allowedMask, threshold, margin, personalSigil, personalThreshold, ms);
        }

        private async Awaitable<float[]> EncodeAsync(float[] normalizedInput)
        {
            using var input = new Tensor<float>(new TensorShape(1, 3, 224, 224), normalizedInput);
            worker.Schedule(input);
            var output = worker.PeekOutput() as Tensor<float>;
            if (output == null) throw new InvalidDataException("Rune model returned no embedding");
            using var cpu = await output.ReadbackAndCloneAsync();
            return cpu.DownloadToArray();
        }

        private async Awaitable<RuneMatch> EncodeAndMatch(float[] normalizedInput,int mask,float threshold,float margin,Stopwatch watch)
        {
            using var input=new Tensor<float>(new TensorShape(1,3,224,224),normalizedInput);
            worker.Schedule(input);
            var output=worker.PeekOutput() as Tensor<float>;
            if(output==null)throw new InvalidDataException("Rune model returned no embedding");
            using var cpu=await output.ReadbackAndCloneAsync();
            return References.Match(cpu.DownloadToArray(),mask,threshold,margin,(float)watch.Elapsed.TotalMilliseconds);
        }

        private async Awaitable<RuneMatch> EncodeAndScoreAsync(float[] normalizedInput,int mask,
            RuneV2RecognitionOptions options,RuneOpenSetProfile profile,Stopwatch watch)
        {
            using var input=new Tensor<float>(new TensorShape(1,3,224,224),normalizedInput);
            worker.Schedule(input);
            var output=worker.PeekOutput() as Tensor<float>;
            if(output==null)throw new InvalidDataException("Rune model returned no embedding");
            using var cpu=await output.ReadbackAndCloneAsync();
            return ScoreEmbedding(cpu.DownloadToArray(),mask,options,profile,(float)watch.Elapsed.TotalMilliseconds);
        }

        private RuneMatch ScoreEmbedding(float[] embedding,int mask,RuneV2RecognitionOptions options,
            RuneOpenSetProfile profile,float milliseconds)
        {
            if(options.OpenSet.EnableEnergyGate||options.OpenSet.EnableRmdsGate)
                return RuneOpenSetScorer.Evaluate(References,embedding,mask,options.OpenSet,profile,milliseconds);
            return References.Match(embedding,mask,options.OpenSet.CosineThreshold,options.OpenSet.CosineMargin,milliseconds);
        }

        public void Dispose()
        {
            disposeRequested=true;
            model=null;
            if(!busy){worker?.Dispose();worker=null;}
        }
    }
}
