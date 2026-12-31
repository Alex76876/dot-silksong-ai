using System;using System.IO;using System.Threading;
using Brújula;
internal static class SpecialistCoachV141 {
 static readonly Experience shared=new Experience(),reflex=new Experience(),attack=new Experience(),resource=new Experience();
 static readonly EpisodeRecall150 memory=new EpisodeRecall150();static int loaded,busy,init;static long last=-10000,lastLog=-10000;
 public static volatile string Text="3 especialistas: observando";
 static string Dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"specialists-evening-20261230-204655");
 static void Ensure(){if(loaded!=0||Interlocked.CompareExchange(ref init,1,0)!=0)return;try{shared.Load(Path.Combine(Dir,"Silksong.model"),"Silksong");reflex.Load(Path.Combine(Dir,"reflejos.model"),"Silksong");attack.Load(Path.Combine(Dir,"ataque.model"),"Silksong");resource.Load(Path.Combine(Dir,"recursos.model"),"Silksong");memory.Load(Dir);Console.WriteLine("EPISODE MEMORY "+memory.Count+" verified train cases; no heldout retrieval");loaded=1;}catch(Exception e){Text="Especialistas sin modelo";Console.WriteLine("SHADOW load "+e.Message);loaded=-1;}}
 static Act Map(MoveKind a){switch(a){case MoveKind.Dodge:return Act.Dodge;case MoveKind.Pogo:return Act.Pogo;case MoveKind.Strike:return Act.Strike;case MoveKind.Spear:return Act.Skill;case MoveKind.Bind:return Act.Heal;case MoveKind.Jump:return Act.Jump;case MoveKind.StepLeft:return Act.Left;case MoveKind.StepRight:return Act.Right;default:return Act.Wait;}}
 static string Best(Frame f,Experience m,int mask,int[] allowed){double best=-1e9;string label="?";foreach(int k in allowed){if((mask&(1<<k))==0)continue;Act a=Map((MoveKind)k);double v=m.Value(f,a)*.75+shared.Value(f,a)*.25;if(v>best){best=v;label=a.ToString();}}return label;}
 static Frame FrameOf(ChoiceFrame f){double q=Math.Max(0,Math.Min(1,f.Confidence/100.0));return new Frame{Self=new Blob{X=.5,Y=.5,Confidence=q},Target=new Blob{X=.5+f.DX/640.0,Y=.5+f.DY/360.0,Confidence=q},VX=f.VX/640.0,VY=f.VY/360.0,Moving=Math.Abs(f.VX)+Math.Abs(f.VY)>8,Life=f.Hp/5.0,Resource=f.Silk*.01};}
 public static void NewFight(){last=lastLog=-10000;Text="Especialistas: nueva pelea";}
 public static void Observe(ChoiceFrame f,Decision d){
   if(f.Time-last<55||Interlocked.CompareExchange(ref busy,1,0)!=0)return;last=f.Time;
   ThreadPool.QueueUserWorkItem(delegate{var timing=System.Diagnostics.Stopwatch.StartNew();try{Ensure();if(loaded!=1)return;var scene=FrameOf(f);string r="?",a="?",v="?";if(scene.Pair&&f.Confidence>=65&&f.DX!=640){r=Best(scene,reflex,d.Mask,new[]{0,6,7,8});a=memory.Attack(f,d.Mask);v=Best(scene,resource,d.Mask,new[]{4,5});}
    string supportR=r=="?"?"?":memory.Support(f,r);string supportV=v=="?"?"?":memory.Support(f,v);Text="REF:"+r+" "+supportR+" ATQ:"+a+" VIDA:"+v+" "+supportV+" (OBS)";
    if(f.Time-lastLog>=500){lastLog=f.Time;Console.WriteLine("SHADOW t="+f.Time+" hp="+f.Hp+" silk="+f.Silk+" conf="+f.Confidence+" mask="+d.Mask+" chosen="+d.Action+" refs="+r+" attack="+a+" resource="+v+" REF_evidence="+supportR+" RESOURCE_evidence="+supportV+" recall="+memory.Recall(f,Map(d.Action).ToString())+"; compute_ms="+timing.Elapsed.TotalMilliseconds.ToString("F2")+"; advice only");}
   }catch(Exception e){Console.WriteLine("SHADOW error "+e.Message);}finally{Interlocked.Exchange(ref busy,0);}});
 }
 public static int Test(){Ensure();if(loaded!=1||memory.Count<100||shared.Count<100||reflex.Count<100||attack.Count<10||resource.Count<10)return 1;var f=new ChoiceFrame{Hp=3,Silk=100,Confidence=98,DX=40,DY=-15,VX=20,VY=0};var scene=FrameOf(f);string r=Best(scene,reflex,(1<<0)|(1<<7),new[]{0,7,8});if(r=="?"||memory.Attack(f,0)!="?"||memory.Attack(f,1<<2)=="?")return 2;Console.WriteLine("PASS read-only three specialists; common experience; unavailable actions excluded; no control");return 0;}
}