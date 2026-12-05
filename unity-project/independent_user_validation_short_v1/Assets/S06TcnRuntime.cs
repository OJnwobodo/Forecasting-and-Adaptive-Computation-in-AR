using System;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using Stopwatch=System.Diagnostics.Stopwatch;

/// <summary>Frozen causal TCN. Sparse required-time evaluation gives the same last-step result.</summary>
public sealed class S06TcnRuntime
{
    [Serializable] private sealed class Layer { public int input,output,dilation; public float[] weight,bias; }
    [Serializable] private sealed class Model {
        public string schema,sourceCandidateSha; public int window,channels,features;
        public string[] channelNames; public float[] xMean,xScale,yMean,yScale,outputWeight,outputBias,thresholds;
        public Layer[] layers;
    }
    [Serializable] private sealed class Parity { public int count,window,channels; public float[] input,expected; }
    private readonly Model model;
    private readonly float[] history,a,b;
    private readonly bool[][] needed;
    private readonly float[] output=new float[2];
    private static readonly double TickMs=1000d/Stopwatch.Frequency;
    public readonly string ModelSha,SourceCandidateSha;
    public readonly int ParityCases;
    public readonly double ParityMaxErrorMs,StartupMs;
    public double ThresholdH5=>model.thresholds[1];
    public int FeatureCount=>model.features;
    public int Calls { get; private set; }
    public double TotalMs { get; private set; }
    public double LastMs { get; private set; }
    public S06TcnRuntime(TextAsset asset,TextAsset parityAsset)
    {
        long start=Stopwatch.GetTimestamp();
        if(asset==null || parityAsset==null)throw new InvalidOperationException("TCN assets missing.");
        using(var sha=SHA256.Create())ModelSha=BitConverter.ToString(sha.ComputeHash(asset.bytes)).Replace("-","").ToLowerInvariant();
        model=JsonUtility.FromJson<Model>(asset.text);SourceCandidateSha=model.sourceCandidateSha;
        if(model.schema!="s06_tcn_flat_v1" || model.window!=32 || model.channels!=29 || model.features!=25 ||
            model.layers.Length!=4 || model.xMean.Length!=29 || model.xScale.Length!=29 || model.thresholds.Length!=2)
            throw new InvalidOperationException("TCN schema mismatch.");
        for(int c=0;c<model.channels;c++)if(model.xScale[c]<=0 || float.IsNaN(model.xScale[c]))throw new InvalidOperationException("Bad normalization.");
        history=new float[model.window*model.channels];a=new float[model.window*32];b=new float[model.window*32];
        needed=new bool[4][];for(int l=0;l<4;l++)needed[l]=new bool[model.window];needed[3][31]=true;
        for(int l=3;l>0;l--)for(int t=0;t<32;t++)if(needed[l][t])for(int k=0;k<3;k++)
        { int before=t-(2-k)*model.layers[l].dilation;if(before>=0)needed[l-1][before]=true; }
        for(int l=0;l<4;l++)
        {
            Layer layer=model.layers[l];
            if(layer.input!=(l==0?29:32) || layer.output!=32 || layer.dilation!=(1<<l) || layer.weight.Length!=layer.input*layer.output*3 || layer.bias.Length!=32)
                throw new InvalidOperationException("Invalid convolution dimensions.");
        }
        var parity=JsonUtility.FromJson<Parity>(parityAsset.text);
        if(parity.count!=64 || parity.window!=32 || parity.channels!=29 || parity.input.Length!=64*32*29 || parity.expected.Length!=128)
            throw new InvalidOperationException("TCN parity schema mismatch.");
        double max=0;
        for(int i=0;i<parity.count;i++)
        {
            NormalizeWindow(parity.input,i*32*29);PredictCore();
            for(int h=0;h<2;h++)max=Math.Max(max,Math.Abs(output[h]-parity.expected[i*2+h]));
        }
        if(double.IsNaN(max) || max>.001)throw new InvalidOperationException("TCN parity failed: "+max+" ms.");
        ParityCases=parity.count;ParityMaxErrorMs=max;Reset();StartupMs=(Stopwatch.GetTimestamp()-start)*TickMs;
    }
    public void Reset() { Array.Clear(history,0,history.Length); }
    private void NormalizeWindow(float[] raw,int offset)
    {
        for(int t=0;t<32;t++)for(int c=0;c<29;c++)
        {
            int index=t*29+c;float value=raw[offset+index];
            history[index]=raw[offset+t*29+28]==0?0:c>=27?value:(value-model.xMean[c])/model.xScale[c];
        }
    }
    public void Predict(float[] features,float pastWork,float pastInterval,bool available,out double h1,out double h5)
    {
        if(features.Length!=25)throw new InvalidOperationException("Wrong feature count.");
        long start=Stopwatch.GetTimestamp();Array.Copy(history,29,history,0,history.Length-29);
        for(int c=0;c<29;c++)
        {
            float value=c<25?features[c]:c==25?pastWork:c==26?pastInterval:c==27?(available?1:0):1;
            history[31*29+c]=c>=27?value:(value-model.xMean[c])/model.xScale[c];
        }
        PredictCore();h1=output[0];h5=output[1];LastMs=(Stopwatch.GetTimestamp()-start)*TickMs;TotalMs+=LastMs;Calls++;
    }
    private void PredictCore()
    {
        float[] input=history;
        for(int l=0;l<4;l++)
        {
            Layer layer=model.layers[l];float[] target=l%2==0?a:b;
            for(int t=0;t<32;t++)if(needed[l][t])for(int o=0;o<32;o++)
            {
                float sum=layer.bias[o];
                for(int k=0;k<3;k++)
                {
                    int before=t-(2-k)*layer.dilation;if(before<0)continue;
                    int origin=before*layer.input,weight=o*layer.input*3+k;
                    for(int i=0;i<layer.input;i++)sum+=input[origin+i]*layer.weight[weight+i*3];
                }
                target[t*32+o]=Math.Max(0,sum);
            }
            input=target;
        }
        for(int h=0;h<2;h++)
        {
            float sum=model.outputBias[h];for(int i=0;i<32;i++)sum+=input[31*32+i]*model.outputWeight[h*32+i];
            output[h]=Math.Max(0,Math.Min(500,sum*model.yScale[h]+model.yMean[h]));
        }
    }
}

/// <summary>One fine-to-coarse switch per grab. No fine-cost forecasts use censored coarse history.</summary>
public sealed class S06TcnPolicy
{
    public bool Coarse { get; private set; }
    public string Cause { get; private set; }="";
    public void Reset(){Coarse=false;Cause="";}
    public bool Decide(int condition,bool available,double past,bool forecast,double h5,double threshold)
    {
        if(Coarse || condition<2)return false;
        if(available && past>5){Coarse=true;Cause=condition==4?"reactive_fallback":"reactive";return true;}
        if(condition==4 && forecast && h5>=threshold){Coarse=true;Cause="predictive";return true;}
        return false;
    }
    public static void Check()
    {
        var p=new S06TcnPolicy();
        if(p.Decide(1,true,20,true,20,5) || p.Decide(2,true,4,true,20,5) || p.Decide(3,true,4,true,20,5))throw new InvalidOperationException("Shadow/reactive used a forecast.");
        if(!p.Decide(2,true,6,true,0,5) || !p.Coarse)throw new InvalidOperationException("Reactive failed.");
        if(p.Decide(2,true,0,true,0,5) || !p.Coarse)throw new InvalidOperationException("Cut was not latched.");
        p.Reset();if(!p.Decide(4,true,4,true,6,5) || p.Cause!="predictive")throw new InvalidOperationException("Predictive failed.");
        p.Reset();if(p.Coarse || p.Decide(4,false,0,false,20,5))throw new InvalidOperationException("Reset/availability failed.");
    }
}
