using System;
using System.Collections;
using System.Reflection;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Bushfire.Game;
using Bushfire.Units;
using Bushfire.Render;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private IEnumerator VerifyFieldHud(Action<bool, string> check)
        {
            const BindingFlags local = BindingFlags.Instance | BindingFlags.NonPublic;
            Type runner = GetType();
            MethodInfo Method(string name) => runner.GetMethod(name, local);
            object Call(string name, params object[] args) => Method(name).Invoke(this, args);
            T Read<T>(string name) => (T)runner.GetField(name, local).GetValue(this);
            void Set(string name, object value) => runner.GetField(name, local).SetValue(this, value);

            StartNewGame();
            // Existing fixture deliberately keeps one committed fire ready, with the clock stopped.
            paused = true;
            profile.Earn(2000000f);
            mission.Season.ImportState(Season.Fire, 6, 0f);
            session.SyncShopYear();
            bool ready = session.TryBuyGarage(session.GarageSites[0].Cell, out _, allowDuringSeason: true) &&
                         session.TryBuyGarage(session.GarageSites[1].Cell, out _, allowDuringSeason: true) &&
                         profile.TryBuy(UpgradeKind.ExtraDozer, out _) &&
                         profile.TryBuy(UpgradeKind.LightHeli, out _) &&
                         profile.TryBuy(UpgradeKind.Lat, out _) &&
                         profile.TryBuy(UpgradeKind.Scooper, out _);
            RebuildForNewFire();
            check(ready, "실제 소방서와 지상·항공 장비를 편성");
            if (!ready) yield break;

            MethodInfo open = Method("OpenHudStation");
            if (open == null)
            {
                check(false, "하단 기지 버튼과 오른쪽 기지 패널이 없다");
                check(false, "장비 상점 탭과 UI 글자 맞춤 경로가 없다");
                yield break;
            }

            Vector3 before = cameraFocus;
            open.Invoke(this, new object[] { 1, true });
            check(Read<int>("openedStation") == 1 && cameraFocus != before, "하단 기지 버튼이 카메라를 이동하고 패널을 연다");
            var truck = unitManager.Trucks[0];
            Call("SelectHudUnit", truck);
            Call("ShowUnitLocation", truck);
            check(unitManager.Selected.Count == 1 && unitManager.Selected[0] == truck && cameraFocus != before,
                "장비 카드 위치 보기와 선택");
            check((bool)Call("TransferHudTruck", 0, 1) && profile.TruckStationOf(0) == 1, "다른 기지로 보내기");
            check((bool)Call("TransferHudTruck", 0, 0) && profile.TruckStationOf(0) == 0, "본부로 가져오기");

            int firstNew = profile.TruckCountFor(config);
            check((bool)Call("BuyHudTruck", 1) && profile.TruckStationOf(firstNew) == 1 &&
                  unitManager.Trucks.Count == firstNew, "기지 구매는 선택한 차고에 다음 편성으로 배정된다");
            for (int i = 0; i < profile.GarageCapacity - 1; i++) Call("TransferHudTruck", i, 1);
            float points = profile.Points;
            check(!(bool)Call("BuyHudTruck", 1) && profile.Points == points, "만차 구매 거부는 차감하지 않는다");

            int nextNew = profile.TruckCountFor(config);
            OpenShop();
            check(BuyItem(session.Catalog.Find(UpgradeKind.ExtraTruck)) && profile.TruckStationOf(nextNew) == 0,
                "장비 상점의 소방차 구매는 본부 배정");
            int garagesBefore = profile.Garages.Count;
            BuyGarageFromPanel(session.GarageSites[2].Cell);
            check(profile.Garages.Count == garagesBefore + 1, "기지 탭의 구매가 후보지를 추가한다");
            CloseShop();
            RebuildForNewFire();
            truck = unitManager.Trucks[0];
            var second = unitManager.Trucks[1];
            truck.TeleportForTest(truck.Position + Vector2.right * 7f);
            check((bool)Call("ReturnHudTruck", truck, truck.StorageStation) && truck.Path.Count > 0, "개별 귀소가 기존 경로를 만든다");
            second.TeleportForTest(second.Position + Vector2.right * 11f);
            check((int)Call("ReturnHudStationTrucks", 1) >= 1 && second.Path.Count > 0, "전체 귀소가 출타 차량에 기존 명령을 준다");

            var key = InputSystem.AddDevice<Keyboard>();
            var mouse = InputSystem.AddDevice<Mouse>();
            var background = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            try
            {
                yield return GarageMouseFrame(mouse, new Vector2(Screen.width * .5f, Screen.height * .5f));
                InputSystem.QueueStateEvent(key, new KeyboardState(Key.F3));
                InputSystem.Update();
                key.MakeCurrent();
                HandleKeys();
                check(Read<bool>("showHudDebug"), "F3 디버그 표시 전환");
                InputSystem.QueueStateEvent(key, new KeyboardState());
                InputSystem.Update();
                Call("ToggleHudDebug");

                Set("openedStation", -1);
                Call("SelectHudUnit", truck);
                ShowUnitLocationForProbe(truck);
                Vector2 target = new(Screen.width * .57f, Screen.height * .49f);
                check(TryGetGridPoint(target, out Vector2 ground), "전술 검증용 지도 지점");
                Type orderType = runner.GetNestedType("HudOrder", BindingFlags.NonPublic);
                Call("SetHudOrder", Enum.Parse(orderType, "Point"));
                yield return GarageClick(mouse, target);
                Vector2Int aimed = truck.OrderTarget;
                TryGetGridPoint(target, out ground);
                unitManager.CommandAt(grid, ToCell(ground), useRoads: true);
                check(aimed == truck.OrderTarget, $"전술 지점 버튼이 기존 지점 명령과 같은 목표를 주문 ({aimed} / {truck.OrderTarget})");
                Vector2 guiPoint = new(Screen.width * .65f, Screen.height - 15f);
                bool blocked = (bool)Call("BlocksFieldHudPointer", guiPoint);
                yield return GarageClick(mouse, new Vector2(guiPoint.x, 15f), MouseButton.Right);
                check(blocked && truck.OrderTarget == aimed, "하단 바 아래로 우클릭 명령이 새지 않는다");
            }
            finally
            {
                InputSystem.RemoveDevice(key);
                InputSystem.RemoveDevice(mouse);
                InputSystem.settings.backgroundBehavior = background;
            }

            Type tabType = runner.GetNestedType("EquipmentTab", BindingFlags.NonPublic);
            Set("auditHudText", true);
            foreach ((int width, int height) in new[] { (1920, 1080), (1280, 720) })
            {
                Screen.SetResolution(width, height, FullScreenMode.Windowed);
                float deadline = Time.realtimeSinceStartup + 8f;
                while ((Screen.width != width || Screen.height != height) && Time.realtimeSinceStartup < deadline)
                    yield return null;
                check(Screen.width == width && Screen.height == height, $"{width}×{height} 실제 Windows 해상도");
                const BindingFlags staticLocal = BindingFlags.Static | BindingFlags.NonPublic;
                Rect RectFor(string name) => (Rect)runner.GetProperty(name, staticLocal).GetValue(null);
                OpenShop();
                Rect alertColumn = (Rect)runner.GetMethod("UiAlertColumn", staticLocal).Invoke(null, null);
                Rect screenRect = new(0f, 0f, Screen.width, Screen.height);
                check(screenRect.Contains(RectFor("HudShopRect").min) && screenRect.Contains(RectFor("HudShopRect").max - Vector2.one) &&
                      !RectFor("HudTopRect").Overlaps(alertColumn) && !RectFor("HudBottomRect").Overlaps(alertColumn) &&
                      !RectFor("HudTopRect").Overlaps(RectFor("HudBottomRect")),
                    $"{width}×{height} 상점 창이 화면 안에 있고 알림 카드 열이 상하단 바와 겹치지 않는다");
                CloseShop();
                paused = true;
                Set("hudTextCount", 0);
                Set("hudEllipsisCount", 0);
                Set("hudTextError", null);

                open.Invoke(this, new object[] { 0, true });
                yield return null;
                yield return null;
                yield return new WaitForEndOfFrame();
                CaptureGarageCheck($"hud-station-{width}x{height}.png");

                OpenShop();
                foreach (string tab in new[] { "Ground", "Air", "Upgrades", "Stations" })
                {
                    Call("SetEquipmentTab", Enum.Parse(tabType, tab));
                    yield return null;
                    yield return null;
                    yield return new WaitForEndOfFrame();
                    CaptureGarageCheck($"shop-{tab}-{width}x{height}.png");
                }
                CloseShop();
                paused = true;
                Call("PublishIncidentReceipt");
                Call("OpenIncidentReceipt", Read<System.Collections.IList>("incidentReceipts").Count - 1);
                yield return null;
                yield return new WaitForEndOfFrame();
                CaptureGarageCheck($"messages-{width}x{height}.png");
                Call("CloseMessageArchive");
                check(Read<int>("hudTextCount") > 100 && Read<int>("hudEllipsisCount") > 0 && Read<string>("hudTextError") == null,
                    $"{width}×{height} UI 측정 및 말줄임 · {Read<int>("hudTextCount")}칸, {Read<string>("hudTextError")}");
            }
            Set("auditHudText", false);

            // 상수라 패턴으로 쓰면 컴파일러가 「늘 참」 경고를 낸다 — 지역 변수로 받아 같은 범위를 본다(상수를 바꾸는 날 이 검사가 잡는다).
            float azimuth = UnitModels.EquipmentPreviewAzimuthDegrees, elevation = UnitModels.EquipmentPreviewElevationDegrees;
            check(azimuth >= 20f && azimuth <= 60f && elevation >= 20f && elevation <= 40f,
                $"⑥ 장비 그림 카메라 — 앞에서 오른쪽 {UnitModels.EquipmentPreviewAzimuthDegrees}° · 위로 {UnitModels.EquipmentPreviewElevationDegrees}° (정면 0°·옆 90°·위 90° 사이)");
            object models = gridRenderer.UnitModels;
            MethodInfo preview = models.GetType().GetMethod("EquipmentThumbnail");
            UpgradeKind[] modelsToCheck = { UpgradeKind.ExtraTruck, UpgradeKind.ExtraCrew, UpgradeKind.ExtraDozer,
                UpgradeKind.LightHeli, UpgradeKind.MediumHeli, UpgradeKind.Seat, UpgradeKind.Lat,
                UpgradeKind.Scooper, UpgradeKind.GarageStation };
            // SEAT is disabled in this catalog. Request its actual mesh without making it purchasable.
            foreach (UpgradeKind kind in modelsToCheck) preview.Invoke(models, new object[] { kind });
            yield return null;
            yield return new WaitForEndOfFrame();
            foreach (UpgradeKind kind in modelsToCheck)
            {
                var texture = (RenderTexture)preview.Invoke(models, new object[] { kind });
                var previous = RenderTexture.active;
                var pixels = new Texture2D(texture ? texture.width : 1, texture ? texture.height : 1, TextureFormat.RGBA32, false);
                int painted = 0, onBorder = 0;
                var shades = new System.Collections.Generic.HashSet<int>();
                if (texture)
                {
                    RenderTexture.active = texture;
                    pixels.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0);
                    Color32[] colors = pixels.GetPixels32();
                    Color32 backgroundColor = colors[0];
                    for (int index = 0; index < colors.Length; index++)
                    {
                        Color32 color = colors[index];
                        if (Math.Abs(color.r - backgroundColor.r) + Math.Abs(color.g - backgroundColor.g) +
                            Math.Abs(color.b - backgroundColor.b) > 18)
                        {
                            painted++;
                            shades.Add(color.r << 16 | color.g << 8 | color.b);
                            int px = index % texture.width, py = index / texture.width;
                            if (px == 0 || py == 0 || px == texture.width - 1 || py == texture.height - 1) onBorder++;
                        }
                    }
                }
                RenderTexture.active = previous;
                if (texture) System.IO.File.WriteAllBytes(System.IO.Path.Combine(SaveService.Directory, $"thumb-{kind}.png"), pixels.EncodeToPNG());
                Destroy(pixels);
                check(painted > 50, $"{kind} 메시 이미지의 실제 픽셀 {painted:N0}개");
                // ⑥ 3/4 각도 — 모델 전체가 화면 안에 있고(가장자리에 안 닿는다) 면마다 음영이 갈려 입체로 보인다(바닥만 보이는 평면 그림이 아니다).
                check(onBorder == 0 && shades.Count >= 3, $"{kind} 3/4 각도 그림 — 가장자리 닿음 {onBorder}픽셀 · 음영 {shades.Count}단계");
            }

            // ⑥-b 업그레이드 아이콘 — 네 항목이 각자 다른 파일에서 읽히고, 어두운 배경에서 보이게 칠해졌고, 라이선스 파일이 같이 있다.
            var hashes = new System.Collections.Generic.HashSet<long>();
            string iconReport = "";
            bool iconsOk = true;
            foreach (var entry in UpgradeIconFiles)
            {
                Texture2D icon = UpgradeIcon(entry.kind);
                int inked = 0;
                long hash = 17;
                if (icon != null)
                    foreach (Color32 pixel in icon.GetPixels32())
                    {
                        if (pixel.a > 128 && pixel.r > 200) inked++;
                        hash = hash * 31 + pixel.a;
                    }
                hashes.Add(hash);
                iconsOk &= icon != null && icon.width == 240 && inked > 300;
                iconReport += $"{entry.kind} {inked}픽셀 ";
            }
            check(iconsOk && hashes.Count == 4, $"⑥ 업그레이드 아이콘 네 개를 읽었다 · 서로 다르다 · 밝게 칠해졌다 ({iconReport.Trim()})");
            check(System.IO.File.Exists(System.IO.Path.Combine(UpgradeIconDirectory, "LICENSE-tabler-icons-MIT.txt")) &&
                  System.IO.File.ReadAllText(System.IO.Path.Combine(UpgradeIconDirectory, "LICENSE-tabler-icons-MIT.txt")).StartsWith("MIT License"),
                "⑥ 아이콘 라이선스 파일(MIT)이 같이 있다");

            void ShowUnitLocationForProbe(Unit unit)
            {
                Call("ShowUnitLocation", unit);
                // Move the probe's target outside the preview list without dragging the camera.
                unitManager.SelectOnly(unit);
            }
        }
    }
}
