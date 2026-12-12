<#
receipt-ui 자체 검사용 실제 마우스 클릭 도구 — Windows SendInput으로 오른쪽 위 초록 영수증 알림 카드를 누르고, 영수증 창의 「세부 내역 펼치기」 · 「세부 내역 접기」 · 「확인」을 차례로 누른다(2026-12-11 UI 개편).
2026-12-11 M3 정리에서 만들었다(PR #18의 Codex 드라이버는 저장소에 없고, 창 메시지(PostMessage)로는 IMGUI 버튼이 안 눌렸다).

  powershell -ExecutionPolicy Bypass -File tools\click_receipt_ui.ps1 -ProcessId <플레이어 PID> -ReadyFile <저장 폴더>\receipt_ui_ready.txt

플레이어(-m1selftest receipt-ui)가 ReadyFile에 「단계 x y 폭 높이」(alert → expand → collapse → confirm 순서 · -Steps alert,expand,collapse,confirm)를 쓰면 그 칸 가운데를 누른다
(좌표는 창 안 픽셀 · 왼쪽 위 원점 — 펼치면 영수증이 커져 버튼이 움직이므로 게임이 매번 적는다). 기본 -Steps는 expand,collapse(옛 사용법).
실제 커서를 움직이므로 도는 동안 마우스를 건드리지 말 것. 끝나면 커서를 원래 자리로 돌린다. 종료 코드 0 = 단계마다 다 눌렀다.
다른 자체 검사도 같은 방식으로 쓴다 — -Steps로 단계 이름을 준다(2026-12-11: title-ready는 -Steps early,ready -ReadyFile …\title_ready.txt).
#>
param([Parameter(Mandatory)][int]$ProcessId, [Parameter(Mandatory)][string]$ReadyFile, [int]$TimeoutSeconds = 300,
  [string[]]$Steps = @('expand', 'collapse'))
$Steps = @($Steps | ForEach-Object { $_ -split ',' } | Where-Object { $_ })   # -File로 부르면 쉼표 목록이 문자열 하나로 온다

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class ReceiptClicker {
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
  [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
  [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public MOUSEINPUT mi; }
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref POINT p);
  [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
  [DllImport("user32.dll")] static extern uint SendInput(uint count, INPUT[] inputs, int size);
  const uint LEFTDOWN = 0x0002, LEFTUP = 0x0004, NOSIZE_NOMOVE = 0x0001 | 0x0002;
  public static void Raise(IntPtr hWnd, bool top) {
    SetWindowPos(hWnd, new IntPtr(top ? -1 : -2), 0, 0, 0, 0, NOSIZE_NOMOVE);   // HWND_TOPMOST / HWND_NOTOPMOST
    if (top) SetForegroundWindow(hWnd);
  }
  public static uint Click(int x, int y) {
    SetCursorPos(x, y);
    System.Threading.Thread.Sleep(80);
    var down = new INPUT[] { new INPUT { type = 0, mi = new MOUSEINPUT { dwFlags = LEFTDOWN } } };
    var up = new INPUT[] { new INPUT { type = 0, mi = new MOUSEINPUT { dwFlags = LEFTUP } } };
    uint sent = SendInput(1, down, Marshal.SizeOf(typeof(INPUT)));
    System.Threading.Thread.Sleep(80);
    return sent + SendInput(1, up, Marshal.SizeOf(typeof(INPUT)));
  }
}
"@
[ReceiptClicker]::SetProcessDPIAware() | Out-Null   # 배율이 걸린 화면에서도 픽셀 좌표가 그대로 맞게

$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
function Wait-Step([string]$step) {
  while ((Get-Date) -lt $deadline) {
    $player = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
    if (-not $player) { throw "플레이어(PID $ProcessId)가 먼저 끝났다 — '$step' 단계" }
    if (Test-Path $ReadyFile) {
      $parts = (Get-Content $ReadyFile -Raw).Trim() -split '\s+'
      if ($parts.Count -eq 5 -and $parts[0] -eq $step) { return , @([double]$parts[1], [double]$parts[2], [double]$parts[3], [double]$parts[4]) }
    }
    Start-Sleep -Milliseconds 200
  }
  throw "'$step' 단계 대기 시간 초과"
}

$saved = New-Object ReceiptClicker+POINT
[ReceiptClicker]::GetCursorPos([ref]$saved) | Out-Null
$exit = 0
try {
  foreach ($step in $Steps) {
    $rect = Wait-Step $step
    $player = Get-Process -Id $ProcessId
    $player.Refresh()
    $hwnd = $player.MainWindowHandle
    if ($hwnd -eq [IntPtr]::Zero) { throw "플레이어 창 핸들을 못 찾았다" }
    $point = New-Object ReceiptClicker+POINT
    $point.X = [int]($rect[0] + $rect[2] / 2); $point.Y = [int]($rect[1] + $rect[3] / 2)
    [ReceiptClicker]::ClientToScreen($hwnd, [ref]$point) | Out-Null
    [ReceiptClicker]::Raise($hwnd, $true)
    Start-Sleep -Milliseconds 300
    $sent = [ReceiptClicker]::Click($point.X, $point.Y)
    [ReceiptClicker]::Raise($hwnd, $false)
    Write-Output "$step : 창 안 ($($rect[0]),$($rect[1]) $($rect[2])x$($rect[3])) → 화면 ($($point.X),$($point.Y)) · SendInput $sent/2"
    if ($sent -ne 2) { $exit = 1 }
    Start-Sleep -Milliseconds 500
  }
}
catch { Write-Output "실패: $($_.Exception.Message)"; $exit = 1 }
finally { [ReceiptClicker]::SetCursorPos($saved.X, $saved.Y) | Out-Null }
exit $exit
