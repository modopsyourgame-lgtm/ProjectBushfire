using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Diagnostics
{
    public static class PerformanceFixture
    {
        public const int Seed = 73451;
        // Stress setup only: no altered physics constants, original forest fuel and native peak intensity.
        public static void MakeLargeFire(FireGrid grid, SimConfig config)
        {
            var cells=(Cell[])typeof(FireGrid).GetField("cells",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(grid);
            var candidates=new List<int>();
            for(int i=0;i<cells.Length;i++)
                if(cells[i].state==CellState.Unburnt && cells[i].fuel!=null && cells[i].fuel.BurnSeconds>=1000f) candidates.Add(i);
            candidates.Sort((a,b)=>
            {
                int ax=a%grid.Width-100, ay=a/grid.Width-100, bx=b%grid.Width-100, by=b/grid.Width-100;
                int d=(ax*ax+ay*ay).CompareTo(bx*bx+by*by);
                return d!=0?d:a.CompareTo(b);
            });
            int first=candidates[0];
            grid.TryIgnite(first%grid.Width,first/grid.Width);
            grid.Tick(config.TickInterval);
            Cell template=cells[first];
            for(int n=0;n<Math.Min(2000,candidates.Count);n++)
            {
                int i=candidates[n];
                cells[i].state=CellState.Burning;
                cells[i].heat=cells[i].fuel.IgnitionEnergy;
                cells[i].burnTimer=cells[i].fuel.BurnSeconds;
                cells[i].fireId=template.fireId;
                cells[i].ignitionTime=grid.SimClock;
                cells[i].spreadRate=template.spreadRate;
                cells[i].peakIntensity=template.peakIntensity;
            }
            grid.Tick(config.TickInterval);
        }
    }
}
