        float sum = 0;
        for (int i = 0; i < 16; i++)
        {
        {
            try
            {
                game.Refresh();
                foreach (ProcessModule mod in game.Modules)
                {
                    if (string.Equals(mod.ModuleName, moduleName, StringComparison.OrdinalIgnoreCase))
                        return mod.BaseAddress.ToInt64();
                }
            }
            catch { }
            Thread.Sleep(300);
        }
        try { return game.MainModule.BaseAddress.ToInt64(); }
        catch { return 0; }
    }
    [STAThread]
    static void Main()
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        string cfg = Path.Combine(dir, "dlwh_offsets.cfg");
        Cfg c = new Cfg();
        if (!File.Exists(cfg)) c.Save(cfg);
        Process game = null;
        for (int i = 0; i < 120 && game == null; i++)
        {
            game = FindGameProcess();
            if (game == null) Thread.Sleep(500);
        }
        if (game == null)
        {
            MessageBox.Show("Процесс игры Deadlock (Deadlock.exe / project8.exe) не найден.", "Deadlock ESP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        M.H = N.OpenProcess(0x0010 | 0x0400, false, game.Id); // PROCESS_VM_READ | PROCESS_QUERY_INFORMATION
        if (M.H == IntPtr.Zero)
        {
            MessageBox.Show("OpenProcess не удался. Запустите программу от имени администратора.", "Deadlock ESP", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        M.Base = FindModuleBase(game, "client.dll");
        if (M.Base == 0)
        {
            M.Close();
            MessageBox.Show("Не удалось получить базовый адрес модуля client.dll.", "Deadlock ESP", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Overlay overlay = new Overlay(cfg, game);
        MenuForm menu = new MenuForm(overlay, game);
        overlay.Show();
        overlay.Start();
        Application.Run(menu);
        M.Close();
    }
}