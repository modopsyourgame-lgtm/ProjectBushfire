using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Profiling;
using Debug = UnityEngine.Debug;

namespace Bushfire.EditorTools
{
    // Explicit CLI-only harness. Never starts on a normal Editor launch.
    [InitializeOnLoad]
    public static class PerformanceHarness
    {
        private static string label, output, environment;
        private static double started;
        private static Process player;
        private static int previousFrame = -1;
        private static bool observedPlay;

        static PerformanceHarness()
        {
            EditorApplication.delayCall+=()=>
            {
                if(!SessionState.GetBool("M1.PerformanceHost",false)) return;
                label=Arg("-m1profile"); output=Arg("-m1profileout");
                environment=SessionState.GetString("M1.PerformanceEnvironment","");
                started=EditorApplication.timeSinceStartup;
                observedPlay=SessionState.GetBool("M1.PerformanceObservedPlay",false);
                EditorApplication.update-=Update;
                EditorApplication.update+=Update;
                ProfilerDriver.enabled=true;
            };
        }

        private static string Arg(string name)
        {
            string[] args=Environment.GetCommandLineArgs();
            for(int i=0;i<args.Length-1;i++) if(args[i]==name) return args[i+1];
            throw new ArgumentException("필수 검사 인자: "+name);
        }

        public static void RunEditor()
        {
            Init("editor");
            EditorSceneManager.OpenScene("Assets/_Project/Scenes/FirePrototype.unity");
            SetGameView1080();
            ProfilerDriver.profileEditor=false;
            ProfilerDriver.enabled=true;
            EditorApplication.update+=Update;
            SessionState.SetBool("M1.PerformanceObservedPlay",true);
            EditorApplication.isPlaying=true;
        }

        public static void BuildAndRunPlayer()
        {
            Init("development");
            BuildTools.BuildWindows(); // caller passes -m1dev and -m1out
            string executable=Path.Combine(Arg("-m1out"),"ProjectBushfire.exe");
            if(!File.Exists(executable)) throw new FileNotFoundException(executable);
            ProfilerDriver.enabled=true;
            var info=new ProcessStartInfo(executable) { UseShellExecute=false, WorkingDirectory=Directory.GetCurrentDirectory(), WindowStyle=ProcessWindowStyle.Normal };
            foreach(string arg in new[]{"-m1profile",label,"-m1profileout",output,"-m1savedir",Path.Combine(output,"save-"+environment+"-"+label),"-logFile",Path.Combine(output,environment+"-"+label+".log")}) info.ArgumentList.Add(arg);
            player=Process.Start(info);
            EditorApplication.update+=Update;
        }

        private static void Init(string env)
        {
            label=Arg("-m1profile"); output=Arg("-m1profileout"); environment=env;
            Directory.CreateDirectory(output);
            started=EditorApplication.timeSinceStartup;
            SessionState.SetBool("M1.PerformanceHost",true);
            SessionState.SetString("M1.PerformanceEnvironment",env);
            var profilerType=typeof(Editor).Assembly.GetType("UnityEditor.ProfilerWindow");
            // Record through the Profiler backend; its live window adds repaint cost
            // and can take focus from the Game view while measuring the Editor.
            foreach(var window in Resources.FindObjectsOfTypeAll(profilerType))
                ((EditorWindow)window).Close();
            ProfilerDriver.deepProfiling=false;
        }

        private static void Update()
        {
            try
            {
                if(EditorApplication.timeSinceStartup-started>600) Finish(3,"성능 검사 제한 시간");
                if(environment=="editor")
                {
                    observedPlay |= EditorApplication.isPlaying;
                    if(observedPlay && !EditorApplication.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode)
                    {
                        Finish(File.Exists(Path.Combine(output,"editor-"+label+".done"))?0:1,"에디터 성능 검사 종료");
                        return;
                    }
                }
                else
                {
                    if(player!=null && player.HasExited) { Finish(player.ExitCode,"플레이어 성능 검사 종료"); return; }
                    string connected=Path.Combine(output,"connected-"+label);
                    if(!File.Exists(connected))
                    {
                        foreach(int id in ProfilerDriver.GetAvailableProfilers())
                        {
                            string name=ProfilerDriver.GetConnectionIdentifier(id);
                            if(name.IndexOf("WindowsPlayer",StringComparison.OrdinalIgnoreCase)>=0 || name.IndexOf("ProjectBushfire",StringComparison.OrdinalIgnoreCase)>=0)
                            {
                                ProfilerDriver.connectedProfiler=id;
                                ProfilerDriver.enabled=true;
                                if(ProfilerDriver.lastFrameIndex>previousFrame && previousFrame>=0)
                                    File.WriteAllText(connected,name+"\nframe="+ProfilerDriver.lastFrameIndex);
                                previousFrame=ProfilerDriver.lastFrameIndex;
                                break;
                            }
                        }
                    }
                }
                for(int c=0;c<4;c++)
                {
                    string request=Path.Combine(output,"capture-"+environment+"-"+label+"-"+c);
                    if(File.Exists(request) && !File.Exists(request+".ack"))
                    {
                        if(!ProfilerDriver.SaveProfile(request+".data"))
                            throw new IOException("Profiler 캡처 저장 실패: "+request);
                        File.WriteAllText(request+".ack","saved frame="+ProfilerDriver.lastFrameIndex);
                    }
                }
            }
            catch(Exception e) { Debug.LogException(e); Finish(1,"성능 검사 실패"); }
        }

        private static void Finish(int code,string message)
        {
            EditorApplication.update-=Update;
            SessionState.SetBool("M1.PerformanceHost",false);
            ProfilerDriver.enabled=false;
            Debug.Log("[성능 호스트] "+message+" · exit="+code);
            EditorApplication.Exit(code);
        }

        private static void SetGameView1080()
        {
            var assembly=typeof(Editor).Assembly;
            var viewType=assembly.GetType("UnityEditor.GameView");
            var sizesType=assembly.GetType("UnityEditor.GameViewSizes");
            var singleton=typeof(ScriptableSingleton<>).MakeGenericType(sizesType);
            object sizes=singleton.GetProperty("instance",BindingFlags.Public|BindingFlags.Static|BindingFlags.FlattenHierarchy).GetValue(null);
            Type groupEnum=assembly.GetType("UnityEditor.GameViewSizeGroupType");
            object group=sizesType.GetMethod("GetGroup").Invoke(sizes,new[]{Enum.Parse(groupEnum,"Standalone")});
            Type sizeType=assembly.GetType("UnityEditor.GameViewSize");
            Type sizeEnum=assembly.GetType("UnityEditor.GameViewSizeType");
            object size=Activator.CreateInstance(sizeType,new object[]{Enum.ToObject(sizeEnum,1),1920,1080,"M1 Performance 1080p"});
            group.GetType().GetMethod("AddCustomSize").Invoke(group,new[]{size});
            int count=(int)group.GetType().GetMethod("GetTotalCount").Invoke(group,null);
            EditorWindow window=EditorWindow.GetWindow(viewType);
            viewType.GetProperty("selectedSizeIndex",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic).SetValue(window,count-1);
            window.Show(); window.maximized=true; window.Focus();
        }
    }
}
