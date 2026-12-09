using Bushfire.Diagnostics;
using System;

namespace Bushfire.Game
{
    /// <summary>
    /// 자동 저장 규칙 한 곳 — 세션의 체크포인트(<see cref="GameSession.Checkpoint"/>)가 서면 스냅샷을 만들어
    /// <see cref="SaveService"/>로 쓴다. 러너와 프로브(<c>Probe Shell Flow</c>)가 <b>같은 클래스</b>를 지난다 — 규칙을 러너에만 두면
    /// 「타이틀부터 이어하기까지 한 바퀴」 검사가 러너의 저장 경로를 못 재고 손으로 복사한 규칙을 재게 된다.
    ///
    /// 저장하지 않는 경우: <see cref="Enabled"/>가 꺼져 있을 때(타이틀 · 개발용 시작 — 임의로 정한 상태가 실제 저장을 덮으면 안 된다),
    /// 판 도중이라 스냅샷이 없을 때(<see cref="GameSession.Capture"/>가 null).
    /// 쓰기가 실패하면 예외를 밖으로 던지지 않고 <see cref="Failed"/>로 알린다 — 자동 저장 실패가 판을 멈추면 안 되지만 조용하면 안 된다.
    /// </summary>
    public sealed class AutoSaver
    {
        private readonly GameSession session;

        /// <summary>꺼져 있으면 체크포인트를 무시한다. 러너가 타이틀 · 개발용 시작에서 끈다.</summary>
        public bool Enabled { get; set; }

        /// <summary>성공한 저장 횟수(프로브가 센다).</summary>
        public int SaveCount { get; private set; }

        public string LastError { get; private set; } = "";

        public event Action<CheckpointReason> Saved;
        public event Action<Exception> Failed;

        public AutoSaver(GameSession session)
        {
            this.session = session ?? throw new ArgumentNullException(nameof(session));
            session.Checkpoint += OnCheckpoint;
        }

        private void OnCheckpoint(CheckpointReason reason)
        {
            if (!Enabled) return;
            if (Write()) Saved?.Invoke(reason);
        }

        /// <summary>지금 상태를 저장한다(메뉴의 「저장하고 타이틀로」). 판 도중이거나 쓰기가 실패하면 거짓.</summary>
        public bool SaveNow()
        {
            // 게이트는 이 클래스가 쥔다 — 타이틀 · 개발용 시작이 호출 지점마다 따로 확인하다 빠뜨려 실제 저장을 덮는 일이 없게.
            if (!Enabled) return false;
            if (!Write()) return false;
            Saved?.Invoke(CheckpointReason.Calendar);
            return true;
        }

        private bool Write()
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.Autosave);
            GameSnapshot snapshot = session.Capture();
            if (snapshot == null) return false;   // 판 도중 — 마지막 체크포인트의 저장이 그대로 남는다

            try
            {
                SaveService.Save(snapshot);
                SaveCount++;
                LastError = "";
                return true;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Failed?.Invoke(e);
                return false;
            }
        }
    }
}
