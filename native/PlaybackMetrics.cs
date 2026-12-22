using System;

namespace Rialto
{
    // Monotonic milliseconds. No history of individual samples and no media identifiers.
    internal sealed class PlaybackMetrics
    {
        internal enum Phase { Loading, Playing, Buffering, Stalled, Paused, Dragging, Seeking, Switching, Ended, Error }
        internal Phase State { get; private set; }
        internal long Startup=-1, BufferMs, Longest, StallMs, SeekMs, LastSeek=-1, PlayingMs;
        internal int Buffers, Stalls, Seeks;
        internal double Minimum=-1, Current=-1;
        internal bool WaitingForSeek { get; private set; }
        private long started, last, stationary, burst, seekElapsed;
        private double position;
        private bool tracking;

        internal PlaybackMetrics(long now)
        {
            started=last=now;
            State=Phase.Loading;
        }

        private void Account(long now)
        {
            long delta=Math.Max(0,now-last);
            last=now;
            if (State==Phase.Buffering)
            {
                BufferMs+=delta;
                burst+=delta;
                Longest=Math.Max(Longest,burst);
            }
            else if (State==Phase.Stalled) StallMs+=delta;
            else if (State==Phase.Seeking) { seekElapsed+=delta; SeekMs+=delta; }
            else if (State==Phase.Playing) PlayingMs+=delta;
        }

        internal void Interrupt(long now,Phase phase)
        {
            Account(now);
            State=phase;
            tracking=false;
            WaitingForSeek=false;
        }

        internal void Seek(long now)
        {
            if (State==Phase.Switching || State==Phase.Error) return;
            Account(now);
            if (!WaitingForSeek) { Seeks++; seekElapsed=0; }
            WaitingForSeek=true;
            tracking=false;
            if (State!=Phase.Paused) State=Phase.Seeking;
        }

        internal void Sample(long now,double pos,double cacheEnd,double duration,bool ready,bool paused,
                             bool buffering,bool dragging,bool eof,bool seeking)
        {
            if (State==Phase.Error || State==Phase.Switching) return;
            long gap=now-last;
            Account(now);
            Current=cacheEnd>0 ? Math.Max(0,cacheEnd-pos) : (buffering?0:-1);
            if (eof) { Interrupt(now,Phase.Ended); return; }
            if (dragging || paused)
            {
                State=dragging?Phase.Dragging:Phase.Paused;
                tracking=false;
                return;
            }
            if (WaitingForSeek)
            {
                if (seeking || buffering || !ready)
                {
                    State=Phase.Seeking;
                    return;
                }
                LastSeek=seekElapsed;
                WaitingForSeek=false;
            }
            if (Startup<0)
            {
                if (!ready || pos<=0 || buffering || seeking) { State=Phase.Loading; return; }
                Startup=Math.Max(0,now-started);
            }
            // No tail samples: the remaining duration itself caps available read-ahead.
            if ((duration<=0 || pos<duration-2) && Current>=0)
            {
                if (Minimum<0 || Current<Minimum) Minimum=Current;
            }
            if (buffering)
            {
                if (State!=Phase.Buffering) { Buffers++; burst=0; }
                State=Phase.Buffering;
                tracking=false;
                return;
            }
            // Only infer a stall from repeated timely samples. A delayed UI tick is not evidence.
            if (!tracking || gap>1500 || Math.Abs(pos-position)>.001 || !ready || seeking)
            {
                stationary=now;
                position=pos;
                tracking=ready && !seeking;
                State=Phase.Playing;
                return;
            }
            if (State!=Phase.Stalled && now-stationary>=600)
            {
                Stalls++;
                StallMs+=now-stationary;
                PlayingMs=Math.Max(0,PlayingMs-(now-stationary));
                State=Phase.Stalled;
            }
        }

        internal string Status
        {
            get {
                switch(State){
                    case Phase.Playing:return "播放中";
                    case Phase.Paused:return "已暂停";
                    case Phase.Buffering:return "正在缓冲";
                    case Phase.Seeking:return "跳转中";
                    case Phase.Dragging:return "拖动中";
                    case Phase.Switching:return "切换画质";
                    case Phase.Stalled:return "进度停滞";
                    case Phase.Ended:return "已结束";
                    case Phase.Error:return "播放失败";
                    default:return "起播中";
                }
            }
        }

        internal static string Seconds(long ms)
        {
            return ms<0?"—":(ms/1000.0).ToString("0.00")+" 秒";
        }
        internal string Low { get { return Minimum<0?"—":Minimum.ToString("0.0")+" 秒"; } }
        internal string Summary()
        {
            return "状态  "+Status+"    顺播时间  "+Seconds(PlayingMs)+
                "\r\n起播耗时  "+Seconds(Startup)+"    最低缓存余量  "+Low+
                "\r\n顺播缓冲  "+Buffers+" 次    累计 "+Seconds(BufferMs)+"    最长 "+Seconds(Longest)+
                "\r\n进度停滞  "+Stalls+" 次    累计 "+Seconds(StallMs)+
                "\r\n跳转等待  "+Seeks+" 次    累计 "+Seconds(SeekMs)+"    最近 "+Seconds(LastSeek);
        }
    }
}
