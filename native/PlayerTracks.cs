using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Rialto
{
    public partial class PlayerOverlayWindow
    {
        private string trackKey, subPreference="", audioPreference="";
        private bool chooseAudio, chooseSub;
        private string _subProbeFid = "";
        private List<DetectedSubInfo> _detectedSubTracks = new List<DetectedSubInfo>();
        private bool _subProbeDone;
        private bool _subProbeRunning;
        private bool _subProbeRetryScheduled;
        private readonly Dictionary<string, string> _cloudSubDetectedLang = new Dictionary<string, string>(StringComparer.Ordinal);

        private void ResetSubProbeState()
        {
            string fid = _file != null ? (_file.Fid ?? "") : "";
            if (_subProbeFid != fid)
            {
                _subProbeFid = fid;
                _detectedSubTracks = new List<DetectedSubInfo>();
                _subProbeDone = false;
                _subProbeRunning = false;
                _subProbeRetryScheduled = false;
            }
        }

        private string ReadChoice(string key)
        {
            object pending;
            return _pendingPrefs.TryGetValue(key,out pending) ? Convert.ToString(pending) : _store.GetPrefStr(key,"");
        }
        private void ReadTrackChoices()
        {
            ResetSubProbeState();
            trackKey="tracks."+AppStore.Sha1Short(_item.Kind+"|"+(string.IsNullOrWhiteSpace(_item.Id)
                ? _item.Title+"|"+_item.Year : _item.Id),24);
            subPreference=ReadChoice(trackKey+".sub");
            audioPreference=ReadChoice(trackKey+".audio");
            _subEnabled=subPreference!="off";
            chooseSub=chooseAudio=true;
        }

        private bool HasAmbiguousEmbeddedSubs(List<MpvTrackInfo> tracks)
        {
            if (tracks == null) return false;
            for (int i = 0; i < tracks.Count; i++)
            {
                var t = tracks[i];
                if (t == null || t.Type != "sub" || t.External) continue;
                string meta = TrackChoice.MetadataLanguage(t);
                if (meta == "" || meta == "zh") return true;
            }
            return false;
        }

        private void EnrichTracksWithDetected(List<MpvTrackInfo> tracks)
        {
            if (tracks == null || _detectedSubTracks == null || _detectedSubTracks.Count == 0) return;
            int embOrd = 0;
            for (int i = 0; i < tracks.Count; i++)
            {
                var t = tracks[i];
                if (t == null || t.Type != "sub" || t.External) continue;
                embOrd++;
                DetectedSubInfo match = null;
                if (t.DemuxId > 0)
                {
                    for (int k = 0; k < _detectedSubTracks.Count; k++)
                    {
                        if (_detectedSubTracks[k].TrackNumber == t.DemuxId) { match = _detectedSubTracks[k]; break; }
                    }
                }
                if (match == null)
                {
                    for (int k = 0; k < _detectedSubTracks.Count; k++)
                    {
                        if (_detectedSubTracks[k].SubOrdinal == embOrd) { match = _detectedSubTracks[k]; break; }
                    }
                }
                if (match != null && !string.IsNullOrEmpty(match.DetectedLang))
                {
                    t.DetectedLang = match.DetectedLang;
                    t.DetectedLabel = match.FriendlyLabel;
                    t.DetectedBitmap = match.IsBitmap;
                }
            }
        }

        private async Task<bool> RunEmbeddedSubProbeAsync(int generation, bool scheduleRetryIfEmpty)
        {
            if (_subProbeDone || _subProbeRunning) return _subProbeDone;
            string proxyUrl = _mpv.GetString("path");
            if (string.IsNullOrEmpty(proxyUrl) || !proxyUrl.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase))
                return false;

            _subProbeRunning = true;
            string fidAtStart = _file != null ? (_file.Fid ?? "") : "";
            try
            {
                var probed = await Task.Run(delegate
                {
                    var snap = LocalStreamProxy.Instance.CaptureCachedSnapshot(proxyUrl);
                    if (snap == null || snap.Header == null) return null;
                    return SubtitleContentProbe.ProbeMkvSnapshot(snap.Header, snap.ContiguousRuns);
                });
                if (generation != _loadGeneration || _eofHandled || (_file != null && (_file.Fid ?? "") != fidAtStart))
                    return false;

                if (probed != null && probed.Count > 0)
                {
                    bool anyDetected = false;
                    for (int i = 0; i < probed.Count; i++)
                    {
                        if (!string.IsNullOrEmpty(probed[i].DetectedLang)) { anyDetected = true; break; }
                    }
                    if (anyDetected)
                    {
                        _detectedSubTracks = probed;
                        _subProbeDone = true;
                        var summary = new List<string>();
                        for (int i = 0; i < probed.Count; i++)
                        {
                            var p = probed[i];
                            summary.Add("#" + p.SubOrdinal + "(t" + p.TrackNumber + ")=" +
                                (string.IsNullOrEmpty(p.DetectedLang) ? "?" : p.DetectedLang) + "(" + p.Samples + ")");
                        }
                        _store.Log("SubProbe: " + string.Join(", ", summary.ToArray()));
                        if (_openPopup == "sub") OpenPopup("sub");
                        return true;
                    }
                    if (scheduleRetryIfEmpty && !_subProbeRetryScheduled)
                    {
                        _subProbeRetryScheduled = true;
                        ScheduleDeferredSubProbe(generation, fidAtStart);
                    }
                }
                return false;
            }
            catch { return false; }
            finally { _subProbeRunning = false; }
        }

        private async void ScheduleDeferredSubProbe(int generation, string fidAtStart)
        {
            int[] delays = new[] { 3500, 6500 };
            for (int i = 0; i < delays.Length; i++)
            {
                await Task.Delay(delays[i]);
                if (_subProbeDone || generation != _loadGeneration || _eofHandled || !IsVisible) return;
                if (_file == null || (_file.Fid ?? "") != fidAtStart) return;
                bool ok = await RunEmbeddedSubProbeAsync(generation, false);
                if (ok)
                {
                    // Auto-upgrade selected embedded track if user hasn't manually picked a local/cloud track
                    if (_subEnabled && string.IsNullOrEmpty(_activeExternalSubPath) && subPreference != "off")
                    {
                        var curTracks = _mpv.GetTracks();
                        EnrichTracksWithDetected(curTracks);
                        var pick = TrackChoice.Pick(curTracks, "sub", subPreference);
                        if (pick != null && !pick.Selected)
                        {
                            int pickScore = TrackChoice.Rank(pick, subPreference, TrackChoice.TrackOrdinal(pick, curTracks));
                            var curSel = curTracks.FirstOrDefault(delegate(MpvTrackInfo x) { return x.Type == "sub" && !x.External && x.Selected; });
                            int curScore = curSel == null ? -1 : TrackChoice.Rank(curSel, subPreference, TrackChoice.TrackOrdinal(curSel, curTracks));
                            if (pickScore > curScore + 5)
                            {
                                _mpv.SetSubTrack(pick.Id);
                                _mpv.SetSubVisible(true);
                                UpdateSubBtnState();
                                if (!string.IsNullOrEmpty(pick.DetectedLabel))
                                    ShowToast("已自动匹配内挂字幕：" + pick.DetectedLabel);
                            }
                        }
                    }
                    return;
                }
            }
        }

        private void RememberChoice(bool audio,string value)
        {
            if (audio) { audioPreference=value; chooseAudio=false; }
            else { subPreference=value; chooseSub=false; }
            if (!string.IsNullOrEmpty(trackKey)) QueueSavePref(trackKey+(audio?".audio":".sub"),value);
        }

        private void SelectAudio(List<MpvTrackInfo> tracks, string preference)
        {
            var pick=TrackChoice.Pick(tracks,"audio",preference.Length==0?"orig":preference);
            if (pick==null && preference=="" && tracks.Any(t=>t.Type=="audio" && t.Selected && (t.Commentary || t.Descriptive)))
                pick=tracks.FirstOrDefault(t=>t.Type=="audio" && !t.Commentary && !t.Descriptive);
            if(pick==null && preference.Length!=0)
                ShowToast("未找到偏好音轨，保留当前音轨");
            if(pick!=null && !pick.Selected) _mpv.SetAudioTrack(pick.Id);
        }

        private void ApplyTrackChoices(List<MpvTrackInfo> tracks)
        {
            if (chooseAudio)
            {
                chooseAudio=false;
                SelectAudio(tracks,audioPreference);
            }
            if (!chooseSub) return;
            chooseSub=false;
            if (!_subEnabled)
            {
                _mpv.SetSubTrack(0);
                _mpv.SetSubVisible(false);
                SetPillBtnText(_subBtn,"字幕","subtitles",false);
                return;
            }
            if (_reattachSubPending && !string.IsNullOrEmpty(_activeExternalSubPath))
            {
                _reattachSubPending = false;
                string subTitle = !string.IsNullOrEmpty(_activeExternalSubTitle)
                    ? _activeExternalSubTitle : SafeFileNameWithoutExtension(_activeExternalSubPath);
                _mpv.AddSubtitle(_activeExternalSubPath, true, subTitle);
                _mpv.SetSubScale(_subScale);
                _mpv.SetSubDelay(_subDelay);
                UpdateSubBtnState();
                return;
            }
            if (string.IsNullOrEmpty(_activeExternalSubPath)) MatchSubtitle(tracks);
        }

        private async void MatchSubtitle(List<MpvTrackInfo> tracks)
        {
            int generation=_loadGeneration, revision=++_subGeneration;
            var pref=subPreference;
            var item=_item;
            var file=_file;
            var candidates=_cloudSubs;
            try
            {
                bool hasAmbig = HasAmbiguousEmbeddedSubs(tracks);
                if (hasAmbig && !_subProbeDone)
                {
                    await RunEmbeddedSubProbeAsync(generation, true);
                    if (generation != _loadGeneration || revision != _subGeneration || _eofHandled) return;
                }
                EnrichTracksWithDetected(tracks);

                var embedded=TrackChoice.Pick(tracks,"sub",pref);
                int best=embedded==null?-1:TrackChoice.Rank(embedded,pref,TrackChoice.TrackOrdinal(embedded,tracks));
                if(embedded!=null)
                {
                    if (!embedded.Selected) _mpv.SetSubTrack(embedded.Id);
                    _mpv.SetSubVisible(true);
                }
                SetPillBtnText(_subBtn,"字幕","subtitles",embedded!=null);
                bool satisfied = best >= 200 || (pref == "hans" && best >= 190);
                if(candidates.Count>0 && (!satisfied || TrackChoice.IsExternalPref(pref)))
                {
                    var cloud=await Task.Run(()=>TrackChoice.PickCloud(candidates,item,file,pref,best));
                    if(generation!=_loadGeneration || revision!=_subGeneration || _eofHandled)return;
                    if(cloud!=null)
                    {
                        var task=AttachCloudSubtitleAsync(cloud,generation,true);
                        revision=_subGeneration;
                        bool ok=await task;
                        if(generation!=_loadGeneration || revision!=_subGeneration)return;
                        if(ok)
                        {
                            best=TrackChoice.Rank(TrackChoice.Cloud(cloud),pref);
                            satisfied = best >= 200;
                        }
                    }
                }
                if (pref != "" && !satisfied)
                {
                    if (hasAmbig && !_subProbeDone)
                        ShowToast("正在分析内挂字幕内容，缓冲到对白后将自动匹配");
                    else
                        ShowToast(best<0?"未找到偏好字幕，可手动加载":"未找到偏好字幕，已使用可用字幕");
                }
                else if (pref != "" && embedded != null && !string.IsNullOrEmpty(embedded.DetectedLabel) &&
                         string.IsNullOrEmpty(_activeExternalSubPath))
                {
                    ShowToast("已匹配内挂字幕：" + embedded.DetectedLabel);
                }
            }
            catch(Exception ex){ _store.Log("Track match: "+ex.GetType().Name); }
        }

        private void SubtitleModes()
        {
            string scope=_item!=null && _item.Kind=="tv"?"本剧":"本片";
            AddPopupHeader(scope+"字幕偏好 · 手动选轨后自动记忆");
            var row=new Grid { Margin=new Thickness(4,3,4,7) };
            var names=new[]{"智能","简中","双语"};
            var values=new[]{"","hans","dual"};
            for(int i=0;i<names.Length;i++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition());
                var value=values[i];
                var b=subPreference==value ? CinemaTheme.CreateIvoryButton(names[i],null,32,12) : CinemaTheme.CreateGlassButton(names[i],null,32,12);
                b.Padding=new Thickness(9,0,9,0);
                b.Margin=new Thickness(2,0,2,0);

                b.Click+=delegate {
                    ClosePopups();
                    _subGeneration++;
                    RemoveActiveExternalSubtitle();
                    _activeExternalSubPath=_activeExternalSubTitle=_activeCloudSubFid="";
                    _reattachSubPending=false;
                    _subEnabled=true;
                    RememberChoice(false,value);
                    chooseSub=true;
                    if(!_isLoadingMedia && _mpv.GetDuration()>0) ApplyTrackChoices(_mpv.GetTracks());
                };
                Grid.SetColumn(b,i);
                row.Children.Add(b);
            }
            _popupContent.Children.Add(row);
        }

        private void AudioModes(List<MpvTrackInfo> tracks)
        {
            string scope=_item!=null && _item.Kind=="tv"?"本剧":"本片";
            AddPopupHeader(scope+"音轨偏好 · 手动选轨后自动记忆");
            AddPopupItem("优先原声","按原声标记",audioPreference=="orig",delegate {
                RememberChoice(true,"orig");
                SelectAudio(tracks,"orig");
                ClosePopups();
            });
            AddPopupItem("智能选择","清除记忆",audioPreference=="",delegate {
                RememberChoice(true,"");
                var pick=TrackChoice.Pick(tracks,"audio","orig") ?? tracks.FirstOrDefault(t=>t.IsDefault);
                if(pick!=null && !pick.Selected)_mpv.SetAudioTrack(pick.Id);
                ShowToast("已恢复智能音轨选择");
                ClosePopups();
            });
        }
    }
}
