using System;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Diagnostics;
using Bushfire.Game;
using Bushfire.Sim;

namespace Bushfire.EditorTools
{
    public static class PerformanceIdentity
    {
        public static void Capture()
        {
            string[] args=Environment.GetCommandLineArgs();
            string output=args[Array.IndexOf(args,"-identityout")+1];
            var original=AssetDatabase.LoadAssetAtPath<SimConfig>("Assets/_Project/Data/SimConfig.asset");
            var catalog=AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            Directory.CreateDirectory(output);
            Action<BinaryWriter,Cell> writeCell=MakeCellWriter();
            for(int fixture=0;fixture<2;fixture++)
            {
                var config=UnityEngine.Object.Instantiate(original);
                using var session=new GameSession(config,catalog,PerformanceFixture.Seed);
                using var buffer=new MemoryStream(4000000);
                using var writer=new BinaryWriter(buffer,Encoding.UTF8,true);
                using var sha=SHA256.Create();
                var checkpoints=new StringBuilder();
                bool prepared=false;
                int tick=0;
                while(session.Mission.Phase!=MissionPhase.Report && tick<100000)
                {
                    session.Advance(config.TickInterval);
                    tick++;
                    if(!prepared && session.Mission.Phase==MissionPhase.Active)
                    {
                        if(fixture==1) PerformanceFixture.MakeLargeFire(session.Grid,config);
                        prepared=true;
                    }
                    if(tick%10==0 || session.Mission.Phase==MissionPhase.Report)
                    {
                        buffer.SetLength(0); buffer.Position=0;
                        for(int y=0;y<session.Grid.Height;y++)
                            for(int x=0;x<session.Grid.Width;x++) writeCell(writer,session.Grid.GetCell(x,y));
                        writer.Flush();
                        byte[] hash=sha.ComputeHash(buffer.GetBuffer(),0,(int)buffer.Length);
                        checkpoints.Append(tick).Append(' ').Append(BitConverter.ToString(hash).Replace("-","")).Append('\n');
                    }
                }
                if(!prepared || session.Mission.Phase!=MissionPhase.Report) throw new InvalidOperationException("동일성 판이 끝나지 않았습니다.");
                File.WriteAllText(Path.Combine(output,"round-"+fixture+".hashes"),checkpoints.ToString());
                File.WriteAllBytes(Path.Combine(output,"round-"+fixture+".cells"),buffer.ToArray());
                File.WriteAllText(Path.Combine(output,"round-"+fixture+".state.json"),JsonUtility.ToJson(session.Capture(),true));
                UnityEngine.Object.DestroyImmediate(config);
                Debug.Log("[셀 동일성] fixture="+fixture+" ticks="+tick+" fields="+typeof(Cell).GetFields().Length);
            }
            Debug.Log("[셀 동일성] 캡처 완료 "+output);
        }

        // Captures every public field, including new ones; does not call any derived grid-stat getters.
        private static Action<BinaryWriter,Cell> MakeCellWriter()
        {
            var writer=Expression.Parameter(typeof(BinaryWriter),"writer");
            var cell=Expression.Parameter(typeof(Cell),"cell");
            var calls=typeof(Cell).GetFields(BindingFlags.Public|BindingFlags.Instance).OrderBy(f=>f.Name).Select(field=>
            {
                Expression value=Expression.Field(cell,field);
                Type type=field.FieldType;
                if(type==typeof(FuelType))
                {
                    value=Expression.Condition(Expression.Equal(value,Expression.Constant(null,type)),Expression.Constant(""),Expression.Property(value,"name"));
                    type=typeof(string);
                }
                else if(type.IsEnum) { value=Expression.Convert(value,typeof(int)); type=typeof(int); }
                MethodInfo method=typeof(BinaryWriter).GetMethod("Write",new[]{type}) ?? throw new InvalidOperationException("미지원 Cell 필드: "+field.Name);
                return (Expression)Expression.Call(writer,method,value);
            });
            return Expression.Lambda<Action<BinaryWriter,Cell>>(Expression.Block(calls),writer,cell).Compile();
        }
    }
}
