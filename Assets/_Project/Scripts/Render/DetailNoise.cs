using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 지형 · 풀이 같이 쓰는 이어 붙는 잡음 텍스처(저장소 안에서 코드로 만든다).
    /// r = 잔 점, g = 덩이, b = 알갱이 · 금, a = 큰 얼룩. 밉맵이 있어 멀리서 지글거리지 않는다.
    /// </summary>
    public static class DetailNoise
    {
        public const int Size = 512;
        private static Texture2D texture;

        public static Texture2D Texture
        {
            get
            {
                if (texture != null) return texture;
                texture = new Texture2D(Size, Size, TextureFormat.RGBA32, true, true)
                { name = "Detail noise", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8, hideFlags = HideFlags.DontSave };
                var pixels = new Color32[Size * Size];
                for (int y = 0; y < Size; y++)
                    for (int x = 0; x < Size; x++)
                    {
                        float u = x / (float)Size, v = y / (float)Size;
                        float r = Fbm(u, v, 64, 3, 1);
                        float g = Fbm(u, v, 12, 4, 2);
                        float b = Fbm(u, v, 128, 2, 3);
                        float a = Fbm(u, v, 5, 4, 4);
                        pixels[y * Size + x] = new Color32(Stretch(r), Stretch(g), Stretch(b), Stretch(a));
                    }
                texture.SetPixels32(pixels);
                texture.Apply(true, true);
                return texture;
            }
        }

        private static byte Stretch(float value) => (byte)Mathf.Clamp(Mathf.RoundToInt((.5f + (value - .5f) * 1.8f) * 255f), 0, 255);

        /// <summary>주기 잡음을 겹친 값(0~1). <paramref name="cells"/> = 한 장에 들어가는 첫 옥타브 칸 수.</summary>
        private static float Fbm(float u, float v, int cells, int octaves, int seed)
        {
            float sum = 0f, amplitude = .5f, total = 0f;
            for (int o = 0; o < octaves; o++)
            {
                int n = Mathf.Min(cells << o, Size);
                sum += Value(u * n, v * n, n, seed + o * 17) * amplitude;
                total += amplitude;
                amplitude *= .5f;
            }
            return sum / total;
        }

        private static float Value(float x, float y, int period, int seed)
        {
            int ix = (int)x, iy = (int)y;
            float tx = x - ix, ty = y - iy;
            tx = tx * tx * (3f - 2f * tx);
            ty = ty * ty * (3f - 2f * ty);
            int x0 = ix % period, x1 = (ix + 1) % period, y0 = iy % period, y1 = (iy + 1) % period;
            return Mathf.Lerp(Mathf.Lerp(Hash(x0, y0, seed), Hash(x1, y0, seed), tx),
                Mathf.Lerp(Hash(x0, y1, seed), Hash(x1, y1, seed), tx), ty);
        }

        private static float Hash(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 2147483647);
                h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xffff) / 65535f;
            }
        }
    }
}
