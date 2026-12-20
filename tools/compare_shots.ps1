<#
캡처 두 묶음을 같은 이름끼리 픽셀로 대 본다 — 성능 작업(2026-12-20)에서 「그림이 그대로인가」를 숫자로 보려고 만들었다.
같은 빌드를 두 번 찍은 묶음끼리(잡음 바닥)와 전/후 묶음끼리를 같이 내면, 전/후 차이가 잡음 바닥 안인지 읽힌다.

  powershell -ExecutionPolicy Bypass -File tools\compare_shots.ps1 -A <폴더> -B <폴더> [-Filter "perf-*.png"] [-DiffOut <폴더>]

열: 같은 픽셀 % · 채널 차 평균(0~255) · 채널 차 최대 · 한 채널이라도 8 넘게 다른 픽셀 %. -DiffOut이면 차이를 10배로 키운 그림을 남긴다(눈 확인용).
#>
param([string]$A, [string]$B, [string]$Filter = '*.png', [string]$DiffOut = '')
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
public static class ShotDiff
{
    public static double[] Compare(string a, string b, string diffPath)
    {
        using (var ia = new Bitmap(a)) using (var ib = new Bitmap(b))
        {
            if (ia.Width != ib.Width || ia.Height != ib.Height) return new double[] { -1, -1, -1, -1 };
            var rect = new Rectangle(0, 0, ia.Width, ia.Height);
            var da = ia.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var db = ib.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            int n = ia.Width * ia.Height;
            var pa = new int[n]; var pb = new int[n];
            Marshal.Copy(da.Scan0, pa, 0, n); Marshal.Copy(db.Scan0, pb, 0, n);
            ia.UnlockBits(da); ib.UnlockBits(db);
            long same = 0, over8 = 0, sum = 0; int max = 0;
            int[] diff = !string.IsNullOrEmpty(diffPath) ? new int[n] : null;   // PowerShell은 $null을 ""로 넘긴다
            for (int i = 0; i < n; i++)
            {
                int x = pa[i], y = pb[i];
                int dr = Math.Abs(((x >> 16) & 255) - ((y >> 16) & 255)), dg = Math.Abs(((x >> 8) & 255) - ((y >> 8) & 255)), dbb = Math.Abs((x & 255) - (y & 255));
                int m = Math.Max(dr, Math.Max(dg, dbb));
                if (m == 0) same++;
                if (m > 8) over8++;
                if (m > max) max = m;
                sum += dr + dg + dbb;
                if (diff != null) { int v = Math.Min(255, m * 10); diff[i] = unchecked((int)0xFF000000) | (v << 16) | (v << 8) | v; }
            }
            if (diff != null)
                using (var o = new Bitmap(ia.Width, ia.Height, PixelFormat.Format32bppArgb))
                {
                    var dd = o.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    Marshal.Copy(diff, 0, dd.Scan0, n);
                    o.UnlockBits(dd);
                    o.Save(diffPath, ImageFormat.Png);
                }
            return new double[] { 100.0 * same / n, sum / (3.0 * n), max, 100.0 * over8 / n };
        }
    }
}
'@
if ($DiffOut) { New-Item -ItemType Directory -Force $DiffOut | Out-Null }
"{0,-28} {1,8} {2,8} {3,6} {4,9}" -f 'shot', 'same%', 'meanΔ', 'maxΔ', '>8 px%'
foreach ($f in Get-ChildItem $A -Filter $Filter | Sort-Object Name) {
  $other = Join-Path $B $f.Name
  if (-not (Test-Path $other)) { "{0,-28} (B에 없음)" -f $f.Name; continue }
  $diffPath = if ($DiffOut) { Join-Path $DiffOut ($f.BaseName + '-diff.png') } else { $null }
  $r = [ShotDiff]::Compare($f.FullName, $other, $diffPath)
  "{0,-28} {1,8:F2} {2,8:F3} {3,6:F0} {4,9:F3}" -f $f.Name, $r[0], $r[1], $r[2], $r[3]
}
