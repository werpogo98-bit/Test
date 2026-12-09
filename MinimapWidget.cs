using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading;

/// <summary>
/// Минимальный снимок одного объекта для мини-карты (value type — без лишних аллокаций).
/// </summary>
public struct MinimapObject
{
    public float X;
    public float Y;
    public float Z;
    public byte Team;
    public bool IsAlive;
    public bool IsLocal;
}

/// <summary>
/// Настройки области экрана и мировых границ мини-карты.
/// </summary>
public struct MinimapConfig
{
    public bool Enabled;

    // Если UseFixedRect == true, используется Rect в клиентских координатах окна.
    // Иначе прямоугольник привязывается к правому нижнему углу с отступами.
    public bool UseFixedRect;
    public Rectangle FixedRect;
    public int Width;
    public int Height;
    public int MarginRight;
    public int MarginBottom;

    // Мировые границы карты
    public float WorldMinX;
    public float WorldMaxX;
    public float WorldMinY;
    public float WorldMaxY;
    public bool InvertY;

    public float MarkerRadius;
    public float ClickHitRadius;

    public static MinimapConfig CreateDefault()
    {
        MinimapConfig c = new MinimapConfig();
        c.Enabled = false;
        c.UseFixedRect = false;
        c.FixedRect = Rectangle.Empty;
        c.Width = 240;
        c.Height = 240;
        c.MarginRight = 20;
        c.MarginBottom = 20;
        c.WorldMinX = -10000f;
        c.WorldMaxX = 10000f;
        c.WorldMinY = -10000f;
        c.WorldMaxY = 10000f;
        c.InvertY = true;
        c.MarkerRadius = 4.5f;
        c.ClickHitRadius = 8.0f;
        return c;
    }
}

/// <summary>
/// Самостоятельный GDI+ виджет мини-карты с кэшированием ресурсов, линейной проекцией,
/// отсечением по мировым границам и отправкой клика по маркеру через SendInput.
/// </summary>
public sealed class MinimapWidget : IDisposable
{
    private struct ProjectedMarker
    {
        public int ScreenX;
        public int ScreenY;
        public byte Team;
    }

    // ---- Win32 SendInput / Virtual Screen ----
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    private const uint INPUT_MOUSE = 0;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION u;
    }

    // ---- Кэшированные GDI+ ресурсы (создаются один раз) ----
    private readonly SolidBrush _bgBrush;
    private readonly Pen _borderPen;
    private readonly Pen _gridPen;
    private readonly Pen _markerOutlinePen;
    private readonly SolidBrush _localBrush;
    private readonly SolidBrush _defaultTeamBrush;
    private readonly Dictionary<byte, SolidBrush> _teamBrushes;

    // ---- Состояние и кэш экранных координат маркеров для hit-test ----
    private MinimapConfig _config;
    private readonly object _hitLock = new object();
    private ProjectedMarker[] _hitMarkers = new ProjectedMarker[64];
    private int _hitMarkerCount;
    private Rectangle _lastScreenMapRect = Rectangle.Empty;
    private bool _disposed;

    public MinimapWidget()
    {
        _config = MinimapConfig.CreateDefault();

        _bgBrush = new SolidBrush(Color.FromArgb(175, 14, 18, 26));
        _borderPen = new Pen(Color.FromArgb(215, 70, 92, 126), 1f);
        _gridPen = new Pen(Color.FromArgb(55, 120, 145, 180), 1f);
        _markerOutlinePen = new Pen(Color.FromArgb(220, 8, 10, 14), 1.25f);
        _localBrush = new SolidBrush(Color.FromArgb(255, 245, 220, 90));
        _defaultTeamBrush = new SolidBrush(Color.FromArgb(245, 210, 218, 232));

        _teamBrushes = new Dictionary<byte, SolidBrush>(8);
        _teamBrushes[2] = new SolidBrush(Color.FromArgb(255, 76, 175, 255)); // Команда 2
        _teamBrushes[3] = new SolidBrush(Color.FromArgb(255, 255, 88, 88));  // Команда 3
    }

    /// <summary>
    /// Обновляет конфигурацию виджета. При выключении мгновенно сбрасывает кэш хит-теста.
    /// </summary>
    public void Configure(MinimapConfig config)
    {
        _config = config;
        if (!config.Enabled)
            ClearHitCache();
    }

    /// <summary>
    /// Задаёт или обновляет кэшированный цвет для конкретного номера команды.
    /// </summary>
    public void SetTeamColor(byte team, Color color)
    {
        SolidBrush oldBrush;
        if (_teamBrushes.TryGetValue(team, out oldBrush) && oldBrush != null)
            oldBrush.Dispose();
        _teamBrushes[team] = new SolidBrush(color);
    }

    /// <summary>
    /// Вычисляет прямоугольник мини-карты в клиентских координатах окна оверлея.
    /// </summary>
    public Rectangle ComputeMapRect(int viewWidth, int viewHeight)
    {
        if (viewWidth <= 0 || viewHeight <= 0)
            return Rectangle.Empty;

        Rectangle r;
        if (_config.UseFixedRect && _config.FixedRect.Width > 0 && _config.FixedRect.Height > 0)
        {
            r = _config.FixedRect;
        }
        else
        {
            int w = Math.Max(32, _config.Width);
            int h = Math.Max(32, _config.Height);
            int x = viewWidth - w - _config.MarginRight;
            int y = viewHeight - h - _config.MarginBottom;
            r = new Rectangle(x, y, w, h);
        }

        // Обрезаем по границам клиентской области
        int left = Math.Max(0, r.Left);
        int top = Math.Max(0, r.Top);
        int right = Math.Min(viewWidth, r.Right);
        int bottom = Math.Min(viewHeight, r.Bottom);
        if (right <= left || bottom <= top)
            return Rectangle.Empty;

        return new Rectangle(left, top, right - left, bottom - top);
    }

    /// <summary>
    /// Линейно переводит мировую точку (worldX, worldY) в пиксели внутри mapRect.
    /// Возвращает false, если точка вне мировых границ (отсечение).
    /// </summary>
    public bool TryWorldToMap(float worldX, float worldY, Rectangle mapRect, out float px, out float py)
    {
        px = 0f;
        py = 0f;

        if (float.IsNaN(worldX) || float.IsNaN(worldY) || float.IsInfinity(worldX) || float.IsInfinity(worldY))
            return false;

        float minX = _config.WorldMinX;
        float maxX = _config.WorldMaxX;
        float minY = _config.WorldMinY;
        float maxY = _config.WorldMaxY;
        if (maxX <= minX || maxY <= minY)
            return false;

        // Строгое отсечение объектов за пределами мировых границ
        if (worldX < minX || worldX > maxX || worldY < minY || worldY > maxY)
            return false;

        float nx = (worldX - minX) / (maxX - minX);
        float ny = (worldY - minY) / (maxY - minY);
        if (_config.InvertY)
            ny = 1f - ny;

        px = mapRect.X + nx * mapRect.Width;
        py = mapRect.Y + ny * mapRect.Height;
        return true;
    }

    /// <summary>
    /// Отрисовывает мини-карту и маркеры живых объектов в существующий Graphics кадра.
    /// Возвращает dirty-прямоугольник для системы очистки (prevDirtyRects/currDirtyRects),
    /// либо Rectangle.Empty, если виджет выключен.
    /// </summary>
    public Rectangle Render(
        Graphics g,
        int viewWidth,
        int viewHeight,
        int windowScreenX,
        int windowScreenY,
        MinimapObject[] objects,
        int objectCount)
    {
        if (_disposed || !_config.Enabled || g == null)
        {
            ClearHitCache();
            return Rectangle.Empty;
        }

        Rectangle mapRect = ComputeMapRect(viewWidth, viewHeight);
        if (mapRect.IsEmpty)
        {
            ClearHitCache();
            return Rectangle.Empty;
        }

        SmoothingMode prevSmoothing = g.SmoothingMode;
        Region prevClip = g.Clip;

        try
        {
            // Фон и рамка без сглаживания (чёткие 1px линии)
            g.SmoothingMode = SmoothingMode.None;
            g.FillRectangle(_bgBrush, mapRect);

            int midX = mapRect.X + mapRect.Width / 2;
            int midY = mapRect.Y + mapRect.Height / 2;
            g.DrawLine(_gridPen, midX, mapRect.Top + 1, midX, mapRect.Bottom - 1);
            g.DrawLine(_gridPen, mapRect.Left + 1, midY, mapRect.Right - 1, midY);
            g.DrawRectangle(_borderPen, mapRect.X, mapRect.Y, mapRect.Width - 1, mapRect.Height - 1);

            // Клиппинг гарантирует, что радиус маркера у самой границы не вылезет за рамку
            g.SetClip(mapRect, CombineMode.Intersect);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float radius = _config.MarkerRadius > 1f ? _config.MarkerRadius : 4.5f;
            float diameter = radius * 2f;

            int hitCount = 0;
            int count = (objects != null) ? Math.Min(objectCount, objects.Length) : 0;

            lock (_hitLock)
            {
                if (count > _hitMarkers.Length)
                    _hitMarkers = new ProjectedMarker[Math.Max(count, _hitMarkers.Length * 2)];

                for (int i = 0; i < count; i++)
                {
                    MinimapObject obj = objects[i];
                    if (!obj.IsAlive)
                        continue;

                    float px, py;
                    if (!TryWorldToMap(obj.X, obj.Y, mapRect, out px, out py))
                        continue;

                    SolidBrush fillBrush = ResolveBrush(obj.Team, obj.IsLocal);
                    float left = px - radius;
                    float top = py - radius;

                    g.FillEllipse(fillBrush, left, top, diameter, diameter);
                    g.DrawEllipse(_markerOutlinePen, left, top, diameter, diameter);

                    _hitMarkers[hitCount].ScreenX = windowScreenX + (int)Math.Round(px);
                    _hitMarkers[hitCount].ScreenY = windowScreenY + (int)Math.Round(py);
                    _hitMarkers[hitCount].Team = obj.Team;
                    hitCount++;
                }

                _hitMarkerCount = hitCount;
                _lastScreenMapRect = new Rectangle(
                    windowScreenX + mapRect.X,
                    windowScreenY + mapRect.Y,
                    mapRect.Width,
                    mapRect.Height);
            }
        }
        finally
        {
            g.Clip = prevClip;
            if (prevClip != null) prevClip.Dispose();
            g.SmoothingMode = prevSmoothing;
        }

        // Небольшой запас (+2 px) чтобы dirty-очистка гарантированно убирала края рамки без следов
        int dl = Math.Max(0, mapRect.Left - 2);
        int dt = Math.Max(0, mapRect.Top - 2);
        int dr = Math.Min(viewWidth, mapRect.Right + 2);
        int db = Math.Min(viewHeight, mapRect.Bottom + 2);
        return (dr > dl && db > dt) ? new Rectangle(dl, dt, dr - dl, db - dt) : Rectangle.Empty;
    }

    /// <summary>
    /// Проверяет попадание экранной точки (screenX, screenY) в маркер на мини-карте.
    /// При попадании возвращает экранные координаты центра ближайшего маркера.
    /// </summary>
    public bool TryHitTestScreen(int screenX, int screenY, out int markerScreenX, out int markerScreenY)
    {
        markerScreenX = 0;
        markerScreenY = 0;

        if (_disposed || !_config.Enabled)
            return false;

        float hitR = _config.ClickHitRadius > 1f ? _config.ClickHitRadius : 8.0f;
        float bestDistSq = hitR * hitR;
        bool found = false;

        lock (_hitLock)
        {
            if (_hitMarkerCount == 0 || !_lastScreenMapRect.Contains(screenX, screenY))
                return false;

            for (int i = 0; i < _hitMarkerCount; i++)
            {
                int dx = screenX - _hitMarkers[i].ScreenX;
                int dy = screenY - _hitMarkers[i].ScreenY;
                float distSq = dx * dx + dy * dy;
                if (distSq <= bestDistSq)
                {
                    bestDistSq = distSq;
                    markerScreenX = _hitMarkers[i].ScreenX;
                    markerScreenY = _hitMarkers[i].ScreenY;
                    found = true;
                }
            }
        }

        return found;
    }

    /// <summary>
    /// Отправляет левый клик мыши в указанные экранные координаты через SendInput
    /// (корректно работает на одном и нескольких мониторах).
    /// </summary>
    public static void SendLeftClickScreen(int screenX, int screenY)
    {
        int vLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vWidth = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        int vHeight = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        if (vWidth <= 1) vWidth = 1;
        if (vHeight <= 1) vHeight = 1;

        int absX = (int)Math.Round(((screenX - vLeft) * 65535.0) / (vWidth - 1));
        int absY = (int)Math.Round(((screenY - vTop) * 65535.0) / (vHeight - 1));
        if (absX < 0) absX = 0; else if (absX > 65535) absX = 65535;
        if (absY < 0) absY = 0; else if (absY > 65535) absY = 65535;

        const uint baseFlags = MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;

        INPUT[] inputs = new INPUT[3];

        inputs[0].type = INPUT_MOUSE;
        inputs[0].u.mi.dx = absX;
        inputs[0].u.mi.dy = absY;
        inputs[0].u.mi.dwFlags = baseFlags | MOUSEEVENTF_MOVE;

        inputs[1].type = INPUT_MOUSE;
        inputs[1].u.mi.dx = absX;
        inputs[1].u.mi.dy = absY;
        inputs[1].u.mi.dwFlags = baseFlags | MOUSEEVENTF_LEFTDOWN;

        inputs[2].type = INPUT_MOUSE;
        inputs[2].u.mi.dx = absX;
        inputs[2].u.mi.dy = absY;
        inputs[2].u.mi.dwFlags = baseFlags | MOUSEEVENTF_LEFTUP;

        SendInput(3, inputs, Marshal.SizeOf(typeof(INPUT)));
    }

    /// <summary>
    /// Удобный метод для вызова из low-level mouse hook: проверяет клик и асинхронно
    /// отправляет SendInput в координаты маркера (чтобы не блокировать хук).
    /// </summary>
    public bool TryHandleClickAsync(int screenX, int screenY)
    {
        int tx, ty;
        if (!TryHitTestScreen(screenX, screenY, out tx, out ty))
            return false;

        ThreadPool.QueueUserWorkItem(delegate
        {
            SendLeftClickScreen(tx, ty);
        });
        return true;
    }

    private SolidBrush ResolveBrush(byte team, bool isLocal)
    {
        if (isLocal)
            return _localBrush;

        SolidBrush brush;
        if (_teamBrushes.TryGetValue(team, out brush) && brush != null)
            return brush;

        return _defaultTeamBrush;
    }

    private void ClearHitCache()
    {
        lock (_hitLock)
        {
            _hitMarkerCount = 0;
            _lastScreenMapRect = Rectangle.Empty;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ClearHitCache();

        _bgBrush.Dispose();
        _borderPen.Dispose();
        _gridPen.Dispose();
        _markerOutlinePen.Dispose();
        _localBrush.Dispose();
        _defaultTeamBrush.Dispose();
        foreach (KeyValuePair<byte, SolidBrush> kv in _teamBrushes)
        {
            if (kv.Value != null) kv.Value.Dispose();
        }
        _teamBrushes.Clear();
    }
}
