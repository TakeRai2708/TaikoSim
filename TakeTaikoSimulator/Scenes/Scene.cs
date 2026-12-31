namespace TakeTaikoSimulator.Scenes
{
    // すべての画面(シーン)の共通ルール
    // 新しい画面を作るときは、これを継承して Draw などを書く
    public abstract class Scene
    {
        // オンラインの入口、選曲、演奏、結果で共通の設定を一時停止する。
        public virtual bool IsOnline => false;

        // この画面で設定パネルを開けるか(演奏画面では false にする)
        public virtual bool CanOpenSettings => true;

        // Discord の「プレイ中」に出す内容（Platform/DiscordPresence.cs）。null なら「メニュー」
        public virtual Platform.DiscordPresence.Info? Presence => null;

        // 同じBGMを指定する画面の間では、再生位置をそのまま引き継ぐ。
        public virtual string? MenuBgmFile => null;
        public virtual bool MenuBgmMuted => false;
        public virtual double MenuBgmLoopMs => 0;

        // キー入力待ち中か(true の間はスクショキーを無視して、キーの登録を優先する)
        public virtual bool IsWaitingKey => false;

        // スマホ：今この画面で使えるキーを、画面のボタンにする（検索・お気に入り・やり直しなど。12/26）
        public virtual (string Text, Raylib_cs.KeyboardKey Key)[] TouchKeys => [];

        // スマホ：下の太鼓を出さない（下の方にあるボタンを、直接さわる画面。12/30）
        public virtual bool TouchDrumHidden => false;
        // スマホ：太鼓を出している画面で、太鼓より先に押せる所か（座標は1920×1080。12/30）
        public virtual bool TouchHit(System.Numerics.Vector2 at) => false;

        // 動画の進み具合（Overlays/VideoBadge.cs）を出す所の、右はしと上。null なら画面の右上。押されたときは VideoBadgePressed
        public virtual System.Numerics.Vector2? VideoBadgePlace => null;
        public virtual void VideoBadgePressed() { }
        public virtual bool VideoBadgeHidden => false;

        // 画面に入ったとき1回だけ呼ばれる
        public virtual void Enter() { }

        // 画面から出るとき1回だけ呼ばれる
        public virtual void Exit() { }

        // 毎フレーム呼ばれる(入力や動きの処理)
        public virtual void Update(float dt) { }

        // 画面を切り替える途中(押しても反応しない間)に、Update のかわりに呼ばれる。見た目の動きだけ進める
        //   例：曲を決めてから幕が閉じるまで、選曲画面のどんちゃんのジャンプを動かす
        public virtual void UpdateBlocked(float dt) { }

        // 設定パネルを開いている間、Update のかわりに呼ばれる。止めてはいけないものだけ進める(ルームの通信。12/22)
        public virtual void UpdateBehindSettings() { }

        // 戻るキー(Esc)が押されたとき
        public virtual void OnBack() { }

        // ファイルやフォルダがウィンドウにドロップされたとき
        public virtual void OnFilesDropped(string[] paths) { }

        // 「閉じますか？」のように、画面全体を止めて聞くとき。止めて、あとで続けられるなら true（演奏は一時停止にする）
        public virtual bool PauseForPrompt() => true;

        // 設定パネルで音量が変わったとき(今鳴っている曲に、すぐ新しい音量をかける)
        //   設定パネルを開いている間は Update が止まるので、ここで直接かけ直す
        public virtual void ApplyVolume() { }

        // 毎フレーム呼ばれる(描画)。座標は1920×1080で考える
        public abstract void Draw();
    }
}
