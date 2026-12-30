using System;
using System.Collections.Concurrent;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace FusionDesk;

internal sealed record AudioCue(string Text, bool Chinese, bool Tone, int Volume)
{
    public static AudioCue From(OperatorInfo op, DesktopOptions settings)
    {
        bool alias = settings.UseAlias && !string.IsNullOrWhiteSpace(op.Alias);
        string name = alias ? op.Alias : op.Id.ToLowerInvariant();
        return new(settings.Announce ? name : "", alias, settings.Beep && !settings.Announce,
            Math.Clamp(settings.Volume,0,100));
    }

    public byte[] ToneWave()
    {
        const int rate = 24000, samples = 2520;
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer,Encoding.ASCII,true);
        writer.Write("RIFF"u8); writer.Write(36 + samples*2); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)1);
        writer.Write(rate); writer.Write(rate*2); writer.Write((short)2); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(samples*2);
        for (int i=0;i<samples;i++)
        {
            double envelope = Math.Min(1,i/100.0)*Math.Min(1,(samples-i)/600.0);
            writer.Write((short)(14400 * Volume/100.0 * envelope * Math.Sin(2*Math.PI*960*i/rate)));
        }
        return buffer.ToArray();
    }
}

// 与 V8 一样，使用系统 SAPI，本地串行播放，语音工作线程不占用 WPF 或板卡会话。
internal sealed class RecognitionAudio : IDisposable
{
    private readonly BlockingCollection<AudioCue> queue = new(24);
    private Thread? worker;
    private volatile bool disposed;
    public event Action<string>? Failed;

    public void Play(AudioCue cue)
    {
        if (disposed || cue.Volume==0 || (!cue.Tone && cue.Text.Length==0)) return;
        if (worker == null)
        {
            worker = new Thread(Work) { IsBackground = true, Name = "Fusion Desk audio" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
        queue.TryAdd(cue);
    }

    private void Work()
    {
        object? voice = null;
        bool? chinese = null;
        try
        {
            foreach (var cue in queue.GetConsumingEnumerable())
            {
                if (disposed) break;
                if (cue.Tone)
                {
                    try
                    {
                        using var stream = new MemoryStream(cue.ToneWave());
                        using var player = new SoundPlayer(stream);
                        player.PlaySync();
                    }
                    catch (Exception) { Failed?.Invoke("提示音播放失败，请检查音频设备。"); }
                }
                if (disposed || cue.Text.Length==0) continue;
                try
                {
                    if (voice == null || chinese != cue.Chinese)
                    {
                        Release(voice);
                        voice = null;
                        voice = CreateSpeaker(cue.Chinese);
                        chinese = cue.Chinese;
                    }
                    Speak(voice,cue);
                }
                catch (Exception)
                {
                    Release(voice);
                    voice = null;
                    Failed?.Invoke("系统语音无法播放，请检查 Windows 语音包和音频设备。");
                }
            }
        }
        finally { Release(voice); queue.Dispose(); }
    }

    internal static object CreateSpeaker(bool chinese)
    {
        var type = Type.GetTypeFromProgID("SAPI.SpVoice",true)!;
        dynamic voice = Activator.CreateInstance(type)!;
        object? voices = null;
        try
        {
            // SAPI 使用十六进制语言 ID。没有对应语音包时沿用系统默认语音。
            voices = voice.GetVoices(chinese ? "Language=804" : "Language=409","");
            dynamic list = voices;
            for (int i=0;i<list.Count;i++)
            {
                object token = list.Item(i);
                try
                {
                    string name = ((dynamic)token).GetDescription();
                    bool preferred = name.Contains(chinese ? "Huihui" : "Zira",StringComparison.OrdinalIgnoreCase);
                    if (i==0 || preferred) voice.Voice = token;
                    if (preferred) break;
                }
                finally { Release(token); }
            }
            return voice;
        }
        catch { Release((object)voice); throw; }
        finally { Release(voices); }
    }

    internal static void Speak(object speaker, AudioCue cue)
    {
        dynamic voice = speaker;
        voice.Volume = (short)cue.Volume;
        voice.Speak(cue.Text, 16); // SVSFIsNotXML，按纯文本朗读
    }

    internal static void Release(object? obj)
    {
        if (obj!=null && Marshal.IsComObject(obj)) Marshal.FinalReleaseComObject(obj);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed=true;
        queue.CompleteAdding();
        if (worker==null) queue.Dispose();
    }
}
