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

        private string ReadChoice(string key)
        {
            object pending;
            return _pendingPrefs.TryGetValue(key,out pending) ? Convert.ToString(pending) : _store.GetPrefStr(key,"");
        }
        private void ReadTrackChoices()
        {
            trackKey="tracks."+AppStore.Sha1Short(_item.Kind+"|"+(string.IsNullOrWhiteSpace(_item.Id)
                ? _item.Title+"|"+_item.Year : _item.Id),24);
            subPreference=ReadChoice(trackKey+".sub");
            audioPreference=ReadChoice(trackKey+".audio");
            _subEnabled=subPreference!="off";
            chooseSub=chooseAudio=true;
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
                var embedded=TrackChoice.Pick(tracks,"sub",pref);
                int best=embedded==null?-1:TrackChoice.Rank(embedded,pref);
                if(embedded!=null)
                {
                    if (!embedded.Selected) _mpv.SetSubTrack(embedded.Id);
                    _mpv.SetSubVisible(true);
                }
                SetPillBtnText(_subBtn,"字幕","subtitles",embedded!=null);
                if(candidates.Count>0 && (best<200 || pref.EndsWith("|external",StringComparison.Ordinal)))
                {
                    var cloud=await Task.Run(()=>TrackChoice.PickCloud(candidates,item,file,pref,best));
                    if(generation!=_loadGeneration || revision!=_subGeneration || _eofHandled)return;
                    if(cloud!=null)
                    {
                        var task=AttachCloudSubtitleAsync(cloud,generation,true);
                        revision=_subGeneration;
                        bool ok=await task;
                        if(generation!=_loadGeneration || revision!=_subGeneration)return;
                        if(ok)best=TrackChoice.Rank(TrackChoice.Cloud(cloud),pref);
                    }
                }
                if(pref!="" && best<200) ShowToast(best<0?"未找到偏好字幕，可手动加载":"未找到偏好字幕，已使用可用字幕");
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
