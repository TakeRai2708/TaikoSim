using System.Numerics;
using Raylib_cs;
using Layout = TakeTaikoSimulator.UI.LayoutAdjustments.Dressing;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// スマホ用の着せ替え（12/26 たけらいが見本を見て OK）。太鼓は出さず、さわって選ぶ
//   左で種類 → 真ん中のカードで選ぶ（さわると試着、なぞるとスクロールだけ） → 右で確かめる → 右の黒い所の「適用」
//   もどる・適用のボタンは mobile/Game/TouchDrum.cs。選ぶ中身・保存・確認の小窓は PC と同じもの（DressingScene.cs）
public sealed partial class DressingScene
{
    private const float PhoneSide = 330, PhoneCards = 1010, PhonePad = 32, PhoneGap = 24, PreviewX = PhoneSide + PhoneCards;
    private static readonly string[] PhoneTabs = { "どんちゃん", "ぷちキャラ", "プレート", "名前・段位" };
    private float phoneScroll, phoneHeight;
    private readonly Thumbnails thumbnails = new();
    private readonly HashSet<string> readyPlates = new();   // もう読んだプレート（1コマに1つずつ読む）
    private bool plateLoaded;

    // 横のボタン用：「適用」を出すか（null なら出さない）。true なら、変えたものがある
    internal bool? TouchApply => readFailed || asking || naming ? null : drafts.Values.Any(d => d.Dirty);
    internal void TouchSave()
    {
        if (TouchApply != true) return;
        Apply();
    }

    public override void Exit() { thumbnails.Clear(); dance.Dispose(); }

    private void DrawPhone()
    {
        Gui.BeginFrame();
        Gui.ResetClip();
        thumbnails.Upload();
        plateLoaded = false;
        bool popup = asking || naming;
        Raylib.ClearBackground(Gui.BackgroundColor);
        UiTheme.FillBackground(new Rectangle(0, 0, Screen.Width, Screen.Height));
        if (popup) Gui.SetClip(new Rectangle(-10, -10, 1, 1));   // 小窓の後ろは押せない

        Raylib.DrawRectangleRec(new Rectangle(0, 0, PhoneSide, Screen.Height), Gui.WithAlpha(Gui.PanelColor, 0.7f));
        for (int i = 0; i < PhoneTabs.Length; i++)
        {
            Rectangle area = new(22, 46 + i * 160, PhoneSide - 44, 144);
            bool on = i == category;
            if (on) SmoothShapes.Rectangle(area, 24, Gui.AccentColor);
            FontManager.Draw(PhoneTabs[i], area.X + 32, area.Y + 54, 36, on ? Gui.OnAccentColor : Gui.TextColor);
            if (!on && !readFailed && Gui.Clicked(area)) { category = i; SyncCursor(); ShowCursor(); MenuSounds.Ka(); }
        }

        if (drafts.ContainsKey(Slot))
        {
            Rectangle cards = new(PhoneSide, 0, PhoneCards, Screen.Height);
            float max = Math.Max(0, phoneHeight - cards.Height);
            if (!popup) phoneScroll -= AppWindow.GetMouseWheelMove() * 100;
            phoneScroll = Math.Clamp(phoneScroll, 0, max);
            Screen.BeginScissorMode((int)cards.X, 0, (int)cards.Width, (int)cards.Height);
            if (!popup) Gui.SetClip(cards);
            phoneHeight = category == 3 ? DrawPhoneName() : DrawPhoneCards();
            Screen.EndScissorMode();
            if (!popup) Gui.ResetClip();
            if (max > 0)
            {
                float thumb = Math.Max(60, cards.Height * cards.Height / phoneHeight);
                SmoothShapes.Rectangle(new Rectangle(PreviewX - 14, (cards.Height - thumb) * phoneScroll / max, 8, thumb), 4, Gui.AccentColor);
            }
            DrawPhonePreview();
        }
        if (error.Length > 0)
        {
            Rectangle bar = new(PhoneSide + PhonePad, 960, Screen.Width - PhoneSide - PhonePad * 2, 90);
            SmoothShapes.Rectangle(bar, 20, Gui.BackgroundColor);
            SmoothShapes.Border(bar, 20, 2, Color.Orange);
            Gui.DrawCentered(error, bar, 26 * Math.Min(1, (bar.Width - 40) / Math.Max(1, FontManager.Measure(error, 26).X)), Color.Orange);
        }
        Gui.ResetClip();
        DrawPopup();
    }

    private (int Columns, float Width, float Height) CardSize()
    {
        int columns = category == 2 ? 2 : 3;   // プレートは横に長いので2列
        return (columns, (PhoneCards - PhonePad * 2 - PhoneGap * (columns - 1)) / columns, category == 2 ? 196 : 300);
    }

    // 種類を変えたとき、今選んでいるカードが見える所までスクロールする
    private void ShowCursor()
    {
        var (columns, _, height) = CardSize();
        phoneScroll = category == 3 ? 0 : Math.Max(0, cursor / columns * (height + PhoneGap) - height);
        phoneHeight = float.MaxValue;   // 高さは、次に描いたときに決まる
    }

    private float DrawPhoneCards()
    {
        var (columns, width, height) = CardSize();
        int clicked = -1;
        for (int i = 0; i < Count; i++)
        {
            Rectangle card = new(PhoneSide + PhonePad + i % columns * (width + PhoneGap), 40 + i / columns * (height + PhoneGap) - phoneScroll, width, height);
            if (card.Y > Screen.Height || card.Y + height < 0) continue;
            bool on = i == cursor;
            SmoothShapes.Rectangle(card, 24, Gui.WithAlpha(UiTheme.P.Card, 1f));
            Rectangle picture = new(card.X + 16, card.Y + 16, width - 32, height - 84);
            DrawCardPicture(i, picture);
            string label = category == 2 && i == 0 ? "おまかせ" : Label(i);
            float size = 30 * Math.Min(1, (width - 32) / Math.Max(1, FontManager.Measure(label, 30).X));
            Gui.DrawCentered(label, new Rectangle(card.X, card.Y + height - 62, width, 52), size, on ? Gui.TextColor : Gui.SubTextColor);
            if (on) SmoothShapes.Border(card, 24, 6, Gui.AccentColor);
            if (Gui.Clicked(card)) clicked = i;
        }
        if (Count == 0) FontManager.Draw("このスキンには素材がありません", PhoneSide + PhonePad, 60, 34, Gui.SubTextColor);
        if (clicked >= 0) Select(clicked);
        return 40 + (Count + columns - 1) / columns * (height + PhoneGap) + 16;
    }

    private void DrawCardPicture(int i, Rectangle area)
    {
        if (category == 2)
        {
            string id = NamePlate.ResolveId(i == 0 ? "" : plates[i - 1], side);
            if (!readyPlates.Contains(id))
            {
                if (plateLoaded) return;
                plateLoaded = true;
                readyPlates.Add(id);
            }
            var plate = PlayerDataStore.Copy(Current.Plate);
            plate.NamePlateId = i == 0 ? "" : plates[i - 1];
            float scale = Math.Min(area.Width / 338, area.Height / 80);
            NamePlate.Draw(Slot, side, area.X + (area.Width - 338 * scale) / 2, area.Y + (area.Height - 80 * scale) / 2, scale, preview: plate);
            return;
        }
        if (category == 1 && i == 0) { Gui.DrawCentered("なし", area, 40, Gui.MutedTextColor); return; }
        string file = category == 0 ? CharaFile(characters[i]) : PuchiFile(puchi[i - 1]);
        if (thumbnails.Get(file, 240, sheet: category == 1) is Texture2D picture) DrawInside(picture, area);
    }

    private static string CharaFile(string id) => Path.Combine(SkinManager.CurrentPath!, "Image/99.Common/Chara", id, "songselect_loop/0.png");
    private static string PuchiFile(string path)
    {
        string folder = Path.Combine(SkinManager.CurrentPath!, path), sheet = Path.Combine(folder, "Chara.png");
        return File.Exists(sheet) ? sheet : Path.Combine(folder, "0.png");
    }

    // 下をそろえて、はみ出さないように置く
    private static Rectangle DrawInside(Texture2D picture, Rectangle area)
    {
        float scale = Math.Min(area.Width / picture.Width, area.Height / picture.Height), w = picture.Width * scale, h = picture.Height * scale;
        Rectangle place = new(area.X + (area.Width - w) / 2, area.Y + area.Height - h, w, h);
        Raylib.DrawTexturePro(picture, new Rectangle(0, 0, picture.Width, picture.Height), place, Vector2.Zero, 0, Color.White);
        return place;
    }

    private float DrawPhoneName()
    {
        float x = PhoneSide + PhonePad, width = PhoneCards - PhonePad * 2, y = 40 - phoneScroll;
        if (Row("名前", Current.Plate.Name)) BeginNameEdit();
        if (Row("称号", Current.Plate.Title.Length == 0 ? "なし" : Current.Plate.Title)) BeginNameEdit(true);
        FontManager.Draw(rankChoices[Slot].Length == 1 ? "段位（合格した段位がありません）" : "段位（合格した段位から選択できます）", x, y + 20, 30, Gui.SakuraColor);
        y += 76;
        float w = (width - PhoneGap) / 2;
        for (int i = 0; i < rankChoices[Slot].Length; i++)
        {
            Rectangle box = new(x + i % 2 * (w + PhoneGap), y + i / 2 * 128, w, 108);
            if (box.Y > Screen.Height || box.Y + box.Height < 0) continue;
            string label = rankChoices[Slot][i].Label;
            if (cursor == i + NameRows ? Gui.PrimaryButton(box, label, 30) : Gui.Button(box, label, 30)) Select(i + NameRows);
        }
        return y + phoneScroll + (rankChoices[Slot].Length + 1) / 2 * 128 + 16;

        bool Row(string label, string value)
        {
            Rectangle row = new(x, y, width, 152);
            y += 152 + PhoneGap;
            SmoothShapes.Rectangle(row, 24, Gui.WithAlpha(UiTheme.P.Card, 1f));
            FontManager.Draw(label, row.X + 32, row.Y + 26, 28, Gui.SubTextColor);
            FontManager.Draw(value, row.X + 32, row.Y + 72, 40 * Math.Min(1, (width - 370) / Math.Max(1, FontManager.Measure(value, 40).X)), Gui.TextColor);
            return Gui.Button(new Rectangle(row.X + width - 32 - 270, row.Y + 24, 270, 104), "変更する", 34);
        }
    }

    // 右：試着中の姿。どんちゃん（ぷちキャラも選んでいれば横に）と、ネームプレート
    private void DrawPhonePreview()
    {
        Rectangle panel = new(PreviewX, 0, Screen.Width - PreviewX, Screen.Height);
        Raylib.DrawRectangleRec(panel, Gui.WithAlpha(Gui.PanelColor, 0.7f));
        float middle = panel.X + panel.Width / 2;
        if (LocalSession.Count > 1)
        {
            for (int player = 0; player < 2; player++)
            {
                if (!LocalSession.Joined[player]) continue;
                Rectangle box = new(panel.X + 30 + player * 268, 40, 252, 100);
                if (player == side) Gui.PrimaryButton(box, $"{player + 1}P", 36);
                else if (Gui.Button(box, $"{player + 1}P", 36)) { side = player; SyncCursor(); ShowCursor(); }
            }
        }
        else Gui.DrawCentered("試着中", new Rectangle(panel.X, 40, panel.Width, 50), 32, Gui.SakuraColor);

        // 足の高さ 690 は PC と同じ（ぷちキャラの置き場所が、この高さで決まっている）
        string? chara = characters.Length == 0 ? null : CosmeticCatalog.Choose(characters, Current.Appearance.DonchanId, Current.Appearance.DonchanType);
        bool pair = Current.Appearance.IsUsePuchiChara && puchi.Length > 0;
        var puchiPlace = (CenterX: middle, Size: 300f);
        if (chara != null && thumbnails.Get(CharaFile(chara), 520) is Texture2D picture)
        {
            Rectangle at = DrawInside(picture, new Rectangle(panel.X + (pair ? 130 : 30), Layout.CharacterBottom - 500, panel.Width - (pair ? 160 : 60), 500));
            puchiPlace = (Math.Max(panel.X + 100, at.X + at.Width / 2 - at.Height * Layout.PairPuchiLeft), Math.Min(200, at.Height * Layout.PairPuchiSize));
        }
        if (pair) PuchiChara.DrawAppearance(Current.Appearance, side, "preview", preview: puchiPlace);
        const float scale = 1.45f;
        NamePlate.Draw(Slot, side, middle - 338 * scale / 2, 760, scale, preview: Current.Plate);
        if (appliedAge >= 0 && !asking && !naming)
            Gui.DrawCentered("保存しました", new Rectangle(panel.X, 910, panel.Width, 60), 36, Raylib.ColorAlpha(Gui.TextColor, Math.Clamp((2 - appliedAge) / .3f, 0, 1)));
        else if (drafts.Values.Any(d => d.Dirty))
            Gui.DrawCentered("右の「適用」を押すと保存されます", new Rectangle(panel.X, 910, panel.Width, 60), 30, Gui.SubTextColor);
    }

    // カードの絵。見えているカードの分だけ、裏のスレッドで読んで小さくしておく（元の絵は大きくて、100 以上ある）
    private sealed class Thumbnails
    {
        private readonly Dictionary<(string, int), Texture2D?> pictures = new();   // null：読んでいる途中か、読めなかった
        private readonly System.Collections.Concurrent.ConcurrentQueue<((string, int) Key, Image Image, int Turn)> loaded = new();
        private int running, turn;

        public Texture2D? Get(string file, int size, bool sheet = false)
        {
            var key = (file, size);
            if (pictures.TryGetValue(key, out Texture2D? ready)) return ready;
            if (Volatile.Read(ref running) >= 2) return null;
            pictures[key] = null;
            Interlocked.Increment(ref running);
            int mine = turn;
            Task.Run(() =>
            {
                try { if (Load(file, size, sheet) is Image image) loaded.Enqueue((key, image, mine)); }
                finally { Interlocked.Decrement(ref running); }
            });
            return null;
        }

        private static Image? Load(string file, int size, bool sheet)
        {
            if (!File.Exists(file)) return null;
            Image image = Raylib.LoadImage(file);
            if (image.Width <= 0) return null;
            // ぷちキャラの 512×256 は横2コマ（Graphics/PuchiChara.cs と同じ）。左の1コマだけにする
            if (sheet && image.Width == 512 && image.Height == 256) Raylib.ImageCrop(ref image, new Rectangle(0, 0, 256, 256));
            Rectangle seen = Raylib.GetImageAlphaBorder(image, 0.05f);
            if (seen.Width > 4 && seen.Height > 4) Raylib.ImageCrop(ref image, seen);
            AlphaBleed.Apply(ref image);
            float scale = Math.Min(1, size / (float)Math.Max(image.Width, image.Height));
            if (scale < 1) Raylib.ImageResize(ref image, Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)));
            return image;
        }

        // GPU へ送るのは、1コマに2枚まで
        public void Upload()
        {
            for (int i = 0; i < 2 && loaded.TryDequeue(out var next); i++)
            {
                if (next.Turn == turn)
                {
                    Texture2D texture = Raylib.LoadTextureFromImage(next.Image);
                    Raylib.SetTextureFilter(texture, TextureFilter.Bilinear);
                    Raylib.SetTextureWrap(texture, TextureWrap.Clamp);
                    pictures[next.Key] = texture;
                }
                Raylib.UnloadImage(next.Image);
            }
        }

        public void Clear()
        {
            turn++;
            foreach (Texture2D? picture in pictures.Values) if (picture is Texture2D texture) Raylib.UnloadTexture(texture);
            pictures.Clear();
            while (loaded.TryDequeue(out var rest)) Raylib.UnloadImage(rest.Image);
        }
    }
}
