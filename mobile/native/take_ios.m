// raylib の iPad・iPhone 用の土台（公式の raylib は iOS に対応していないので、ここで足す）
//   ・画面：UIKit の画面（CAEAGLLayer）に OpenGL ES 3.0 で描く。Android 版と同じ描き方なので、本体のシェーダーがそのまま使える
//   ・スレッド：UIKit はメインのスレッド、ゲーム（raylib）は C# が作る別のスレッド。やりとりは下の「列」とロックだけ
//   ・タッチと外付けキーボードを、起きた時刻つきで全部ためる（TakeNextTouch の形は take_android.c と同じ）
//   raylib の中の状態（CORE）を触るため、rcore.c をここで取りこむ（rcore.c だけを別にコンパイルしない）
#define GLES_SILENCE_DEPRECATION
#include <stdint.h>
#include <stdatomic.h>
#include <pthread.h>
#include <time.h>
#import <UIKit/UIKit.h>
#import <QuartzCore/QuartzCore.h>
#import <OpenGLES/EAGL.h>
#import <OpenGLES/EAGLDrawable.h>
static int takeFlushes;            // 描画を GPU へ送った回数（build-native-ios.sh で rlgl.h に数える行を足す）
static unsigned int takeScreenFbo; // 画面の FBO。iOS では画面が 0 番ではないので、rlgl.h の「0 番に戻す」をこれに変える
// rcore.c の中だけで使う型の名前が、Apple のものとぶつかる
#define Size TakeSize
#define Point TakePoint
#include "rcore.c"
#undef Size
#undef Point

#define EXPORT __attribute__((visibility("default")))
#define TAKE_QUEUE 1024   // 2のべき乗
#define TAKE_KEYS 128
#define TAKE_FINGERS 20

typedef struct { int64_t eventNs; int32_t action, id; float x, y; } TakeTouch;   // action：1 触れた・0 離した・3 動いた

// ===== メインのスレッド → ゲームのスレッド =====
// どちらの列も、入れるのはメインだけ、出すのはゲームだけ
static TakeTouch takeQueue[TAKE_QUEUE];
static atomic_uint takeHead, takeTail, takeDropped;
static struct { int key, down; } takeKeys[TAKE_KEYS];
static atomic_uint takeKeyHead, takeKeyTail;
static atomic_uint takeKeyLost;                    // 列があふれた・裏に回った：押しっぱなしが残らないように全部離す

static pthread_mutex_t takeLock = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t takeChanged = PTHREAD_COND_INITIALIZER;
// ↓ takeLock で守る
static int takeWidth, takeHeight;                  // 画面の本当の大きさ（ピクセル）
static bool takeResized;                           // 大きさが変わった（ゲームのスレッドで画面を作り直す）
static bool takeActive;                            // 見えているか
static bool takeWasHidden;                         // 前に聞かれてから、裏に回ったか（裏ではゲームが止まるので、戻ったあとに1回だけ伝える）
static bool takeParked;                            // ゲームのスレッドが GPU を使わない所で止まっているか
static bool takeTick;                              // 画面の書きかえの合図が来ているか
static int takeHz = 60;
static float takeSafeSide;                        // 左右の、角の丸みやカメラで欠ける幅（ピクセル。広いほう）

static CAEAGLLayer *takeLayer;                     // 作るのはメイン。最初の大きさが決まったあとは変わらない
static __weak UIViewController *takeController;
static CADisplayLink *takeLink;

// タッチ・CADisplayLink と同じ時計（起動してからの時間。スリープ中は進まない）
EXPORT void TakeKey(int key, int down);
EXPORT int64_t TakeNowNs(void) { return (int64_t)clock_gettime_nsec_np(CLOCK_UPTIME_RAW); }

static void pushTouch(double seconds, int action, int id, CGPoint at, CGFloat scale)
{
    unsigned head = atomic_load(&takeHead), used = head - atomic_load(&takeTail);
    // 動いた分は、いっぱいなら捨ててよい（叩いた・離したを取りこぼさないのが先）
    if (action == 3 && used >= TAKE_QUEUE/2) return;
    if (used >= TAKE_QUEUE) { atomic_fetch_add(&takeDropped, 1); return; }
    takeQueue[head%TAKE_QUEUE] = (TakeTouch){ (int64_t)(seconds*1e9), action, id, (float)(at.x*scale), (float)(at.y*scale) };
    atomic_store(&takeHead, head + 1);
}

static void pushKey(int key, int down)
{
    if (key <= 0 || key >= MAX_KEYBOARD_KEYS) return;
    unsigned head = atomic_load(&takeKeyHead);
    if (head - atomic_load(&takeKeyTail) >= TAKE_KEYS) { atomic_store(&takeKeyLost, 1); return; }
    takeKeys[head%TAKE_KEYS].key = key;
    takeKeys[head%TAKE_KEYS].down = down;
    atomic_store(&takeKeyHead, head + 1);
}

// 外付けキーボード：USB のキー番号（HID）→ raylib のキー番号
static int raylibKey(long hid)
{
    static const short table[] = {   // 0x28（Enter）から 0x38（/）まで
        KEY_ENTER, KEY_ESCAPE, KEY_BACKSPACE, KEY_TAB, KEY_SPACE, KEY_MINUS, KEY_EQUAL, KEY_LEFT_BRACKET, KEY_RIGHT_BRACKET,
        KEY_BACKSLASH, KEY_BACKSLASH, KEY_SEMICOLON, KEY_APOSTROPHE, KEY_GRAVE, KEY_COMMA, KEY_PERIOD, KEY_SLASH };
    if (hid >= 0x04 && hid <= 0x1D) return KEY_A + (int)(hid - 0x04);
    if (hid >= 0x1E && hid <= 0x26) return KEY_ONE + (int)(hid - 0x1E);
    if (hid == 0x27) return KEY_ZERO;
    if (hid >= 0x28 && hid <= 0x38) return table[hid - 0x28];
    if (hid >= 0x3A && hid <= 0x45) return KEY_F1 + (int)(hid - 0x3A);
    switch (hid)
    {
        case 0x4A: return KEY_HOME;
        case 0x4B: return KEY_PAGE_UP;
        case 0x4C: return KEY_DELETE;
        case 0x4D: return KEY_END;
        case 0x4E: return KEY_PAGE_DOWN;
        case 0x4F: return KEY_RIGHT;
        case 0x50: return KEY_LEFT;
        case 0x51: return KEY_DOWN;
        case 0x52: return KEY_UP;
        case 0x58: return KEY_KP_ENTER;
        case 0xE0: return KEY_LEFT_CONTROL;
        case 0xE1: return KEY_LEFT_SHIFT;
        case 0xE2: return KEY_LEFT_ALT;
        case 0xE3: return KEY_LEFT_SUPER;
        case 0xE4: return KEY_RIGHT_CONTROL;
        case 0xE5: return KEY_RIGHT_SHIFT;
        case 0xE6: return KEY_RIGHT_ALT;
        case 0xE7: return KEY_RIGHT_SUPER;
        default: return 0;
    }
}

// ===== 画面（メインのスレッド） =====

@interface TakeView : UIView
@end

@implementation TakeView
{
    UITouch *fingers[TAKE_FINGERS];   // 指 → 番号。触れている間だけ持つ
}

+ (Class)layerClass { return [CAEAGLLayer class]; }

- (instancetype)initWithFrame:(CGRect)frame
{
    if ((self = [super initWithFrame:frame]))
    {
        self.multipleTouchEnabled = YES;
        self.opaque = YES;
        CAEAGLLayer *layer = (CAEAGLLayer *)self.layer;
        layer.opaque = YES;
        layer.drawableProperties = @{ kEAGLDrawablePropertyRetainedBacking: @NO, kEAGLDrawablePropertyColorFormat: kEAGLColorFormatRGBA8 };
    }
    return self;
}

- (BOOL)canBecomeFirstResponder { return YES; }

- (void)didMoveToWindow
{
    [super didMoveToWindow];
    if (!self.window) return;
    [self becomeFirstResponder];   // 外付けキーボードを受け取る
    // iOS は、画面のはじの操作かどうかを見きわめる間、触れたことをアプリに伝えるのを遅らせる。太鼓なので、すぐ受け取る
    for (UIGestureRecognizer *gesture in self.window.gestureRecognizers) gesture.delaysTouchesBegan = NO;
}

// 3本指の「コピー・取り消す」を使わない（何本もの指で叩くと、その操作だと思われてタッチが取り上げられる）
- (UIEditingInteractionConfiguration)editingInteractionConfiguration { return UIEditingInteractionConfigurationNone; }

- (void)safeAreaInsetsDidChange { [super safeAreaInsetsDidChange]; [self setNeedsLayout]; }

- (void)layoutSubviews
{
    [super layoutSubviews];
    UIScreen *screen = self.window.windowScene.screen;
    if (!screen) return;
    self.contentScaleFactor = screen.nativeScale;
    int width = (int)lround(self.bounds.size.width*self.contentScaleFactor), height = (int)lround(self.bounds.size.height*self.contentScaleFactor);
    if (width <= 0 || height <= 0) return;
    pthread_mutex_lock(&takeLock);
    takeLayer = (CAEAGLLayer *)self.layer;
    takeHz = (int)screen.maximumFramesPerSecond;
    takeSafeSide = (float)(MAX(self.safeAreaInsets.left, self.safeAreaInsets.right)*self.contentScaleFactor);
    if (width != takeWidth || height != takeHeight) { takeWidth = width; takeHeight = height; takeResized = true; }
    pthread_cond_broadcast(&takeChanged);
    pthread_mutex_unlock(&takeLock);
}

- (int)numberOf:(UITouch *)touch add:(BOOL)add
{
    for (int i = 0; i < TAKE_FINGERS; i++) if (fingers[i] == touch) return i;
    if (add) for (int i = 0; i < TAKE_FINGERS; i++) if (!fingers[i]) { fingers[i] = touch; return i; }
    return -1;
}

- (void)send:(NSSet<UITouch *> *)touches action:(int)action
{
    for (UITouch *touch in touches)
    {
        int id = [self numberOf:touch add:action == 1];
        if (id < 0) continue;
        pushTouch(touch.timestamp, action, id, [touch locationInView:self], self.contentScaleFactor);
        if (action == 0) fingers[id] = nil;
    }
}

- (void)touchesBegan:(NSSet<UITouch *> *)touches withEvent:(UIEvent *)event { [self send:touches action:1]; }
- (void)touchesMoved:(NSSet<UITouch *> *)touches withEvent:(UIEvent *)event { [self send:touches action:3]; }
- (void)touchesEnded:(NSSet<UITouch *> *)touches withEvent:(UIEvent *)event { [self send:touches action:0]; }
- (void)touchesCancelled:(NSSet<UITouch *> *)touches withEvent:(UIEvent *)event { [self send:touches action:0]; }

- (void)keys:(NSSet<UIPress *> *)presses down:(int)down rest:(NSMutableSet<UIPress *> *)rest
{
    for (UIPress *press in presses)
    {
        int key = press.key ? raylibKey(press.key.keyCode) : 0;
        if (key) pushKey(key, down); else [rest addObject:press];
    }
}

- (void)pressesBegan:(NSSet<UIPress *> *)presses withEvent:(UIPressesEvent *)event
{
    NSMutableSet *rest = [NSMutableSet set];
    [self keys:presses down:1 rest:rest];
    if (rest.count) [super pressesBegan:rest withEvent:event];
}

- (void)pressesEnded:(NSSet<UIPress *> *)presses withEvent:(UIPressesEvent *)event
{
    NSMutableSet *rest = [NSMutableSet set];
    [self keys:presses down:0 rest:rest];
    if (rest.count) [super pressesEnded:rest withEvent:event];
}

- (void)pressesCancelled:(NSSet<UIPress *> *)presses withEvent:(UIPressesEvent *)event
{
    NSMutableSet *rest = [NSMutableSet set];
    [self keys:presses down:0 rest:rest];
    if (rest.count) [super pressesCancelled:rest withEvent:event];
}
@end

@interface TakeViewController : UIViewController
@end

@implementation TakeViewController
- (void)loadView { self.view = [[TakeView alloc] initWithFrame:UIScreen.mainScreen.bounds]; }
- (BOOL)prefersStatusBarHidden { return YES; }
- (UIInterfaceOrientationMask)supportedInterfaceOrientations { return UIInterfaceOrientationMaskLandscape; }
// 太鼓は画面の下にあるので、1回目のはじからのスワイプではホームに戻らないようにする（2回目で戻る）
- (UIRectEdge)preferredScreenEdgesDeferringSystemGestures { return UIRectEdgeAll; }

- (void)viewDidLoad
{
    [super viewDidLoad];
    takeLink = [CADisplayLink displayLinkWithTarget:self selector:@selector(tick)];
    [takeLink addToRunLoop:NSRunLoop.mainRunLoop forMode:NSRunLoopCommonModes];
    NSNotificationCenter *center = NSNotificationCenter.defaultCenter;
    [center addObserver:self selector:@selector(hide) name:UIApplicationDidEnterBackgroundNotification object:nil];
    [center addObserver:self selector:@selector(show) name:UIApplicationWillEnterForegroundNotification object:nil];
    [center addObserver:self selector:@selector(show) name:UIApplicationDidBecomeActiveNotification object:nil];
    // アプリが手前に出たあとで、この画面を作ったとき（合図はもう終わっている）
    if (UIApplication.sharedApplication.applicationState == UIApplicationStateActive) [self show];
}

- (void)tick
{
    pthread_mutex_lock(&takeLock);
    takeTick = true;
    pthread_cond_broadcast(&takeChanged);
    pthread_mutex_unlock(&takeLock);
}

- (void)show
{
    takeLink.paused = NO;
    pthread_mutex_lock(&takeLock);
    takeActive = true;
    pthread_cond_broadcast(&takeChanged);
    pthread_mutex_unlock(&takeLock);
}

// 裏に回ったあとに GPU を使うと、iOS にアプリを止められる。ゲームのスレッドが止まるのを待ってから戻る
- (void)hide
{
    takeLink.paused = YES;
    atomic_store(&takeKeyLost, 1);
    struct timespec limit;
    clock_gettime(CLOCK_REALTIME, &limit);
    limit.tv_sec += 3;   // iOS が待ってくれるのは約5秒
    pthread_mutex_lock(&takeLock);
    takeActive = false;
    takeWasHidden = true;
    pthread_cond_broadcast(&takeChanged);
    while (!takeParked && CORE.Window.ready && pthread_cond_timedwait(&takeChanged, &takeLock, &limit) == 0) { }
    pthread_mutex_unlock(&takeLock);
}
@end

// 画面を作る（メインのスレッドで1回だけ）。返すのは UIViewController。C# が窓に入れる
EXPORT void *TakeCreateController(void)
{
    static UIViewController *keep;
    if (!keep) keep = [[TakeViewController alloc] init];
    takeController = keep;
    return (__bridge void *)keep;
}

// 速いほう（120Hz など）か 60Hz。選ぶのは iPad なので、結果は実測で見る
EXPORT void TakeSetHighRefresh(int high)
{
    dispatch_async(dispatch_get_main_queue(), ^{
        float hz = high ? (float)takeController.view.window.windowScene.screen.maximumFramesPerSecond : 60;
        if (hz < 60) hz = 60;
        takeLink.preferredFrameRateRange = CAFrameRateRangeMake(high ? 80 > hz ? hz : 80 : 60, hz, hz);
    });
}

// ===== ここから下はゲームのスレッド =====

static EAGLContext *takeContext;
static GLuint takeColor;

static bool makeScreen(void)
{
    pthread_mutex_lock(&takeLock);
    CAEAGLLayer *layer = takeLayer;
    takeResized = false;
    pthread_mutex_unlock(&takeLock);

    if (!takeScreenFbo) { glGenFramebuffers(1, &takeScreenFbo); glGenRenderbuffers(1, &takeColor); }
    glBindRenderbuffer(GL_RENDERBUFFER, takeColor);
    if (![takeContext renderbufferStorage:GL_RENDERBUFFER fromDrawable:layer]) return false;
    [CATransaction flush];   // メインでないスレッドで層を触ったので、ここで反映する
    glBindFramebuffer(GL_FRAMEBUFFER, takeScreenFbo);
    glFramebufferRenderbuffer(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_RENDERBUFFER, takeColor);
    if (glCheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE) return false;
    GLint width = 0, height = 0;
    glGetRenderbufferParameteriv(GL_RENDERBUFFER, GL_RENDERBUFFER_WIDTH, &width);
    glGetRenderbufferParameteriv(GL_RENDERBUFFER, GL_RENDERBUFFER_HEIGHT, &height);
    CORE.Window.display.width = CORE.Window.screen.width = CORE.Window.render.width = CORE.Window.currentFbo.width = width;
    CORE.Window.display.height = CORE.Window.screen.height = CORE.Window.render.height = CORE.Window.currentFbo.height = height;
    return true;
}

// 見えていない間は、GPU を使わずにここで待つ
static void waitVisible(void)
{
    pthread_mutex_lock(&takeLock);
    if (!takeActive)
    {
        pthread_mutex_unlock(&takeLock);
        glFinish();
        pthread_mutex_lock(&takeLock);
        takeParked = true;
        pthread_cond_broadcast(&takeChanged);
        while (!takeActive) pthread_cond_wait(&takeChanged, &takeLock);
        takeParked = false;
    }
    pthread_mutex_unlock(&takeLock);
}

int InitPlatform(void)
{
    // 画面の大きさが決まって、手前に出るまで待つ
    pthread_mutex_lock(&takeLock);
    while (!takeLayer || takeWidth == 0 || !takeActive) pthread_cond_wait(&takeChanged, &takeLock);
    pthread_mutex_unlock(&takeLock);

    takeContext = [[EAGLContext alloc] initWithAPI:kEAGLRenderingAPIOpenGLES3];
    if (!takeContext || ![EAGLContext setCurrentContext:takeContext] || !makeScreen())
    {
        TRACELOG(LOG_WARNING, "PLATFORM: IOS: Failed to initialize OpenGL ES 3.0");
        return -1;
    }
    FLAG_SET(CORE.Window.flags, FLAG_FULLSCREEN_MODE);
    FLAG_SET(CORE.Window.flags, FLAG_VSYNC_HINT);
    CORE.Window.ready = true;
    TRACELOG(LOG_INFO, "DISPLAY: Device initialized successfully (%i x %i)", CORE.Window.screen.width, CORE.Window.screen.height);
    rlLoadExtensions(NULL);
    CORE.Time.base = (unsigned long long)TakeNowNs();   // Apple では InitTimer が基準の時刻を入れない
    InitTimer();
    CORE.Storage.basePath = GetWorkingDirectory();
    TRACELOG(LOG_INFO, "PLATFORM: IOS: Initialized successfully");
    return 0;
}

void ClosePlatform(void)
{
    if (takeColor) glDeleteRenderbuffers(1, &takeColor);
    if (takeScreenFbo) glDeleteFramebuffers(1, &takeScreenFbo);
    takeColor = takeScreenFbo = 0;
    [EAGLContext setCurrentContext:nil];
    takeContext = nil;
}

void SwapScreenBuffer(void)
{
    @autoreleasepool
    {
        glBindRenderbuffer(GL_RENDERBUFFER, takeColor);
        [takeContext presentRenderbuffer:GL_RENDERBUFFER];
        waitVisible();

        // 次の書きかえの合図まで待つ（描いた絵を何枚もためない＝遅れを増やさない）。合図が来ないときは 0.1秒であきらめる
        struct timespec limit;
        clock_gettime(CLOCK_REALTIME, &limit);
        limit.tv_nsec += 100000000;
        if (limit.tv_nsec >= 1000000000) { limit.tv_sec++; limit.tv_nsec -= 1000000000; }
        pthread_mutex_lock(&takeLock);
        while (!takeTick && takeActive && pthread_cond_timedwait(&takeChanged, &takeLock, &limit) == 0) { }
        takeTick = false;
        bool resized = takeResized;
        pthread_mutex_unlock(&takeLock);
        waitVisible();

        CORE.Window.resizedLastFrame = false;
        if (resized)
        {
            if (makeScreen()) { SetupViewport(CORE.Window.render.width, CORE.Window.render.height); CORE.Window.resizedLastFrame = true; }
            else TRACELOG(LOG_WARNING, "PLATFORM: IOS: Failed to resize the screen");
        }
        glBindFramebuffer(GL_FRAMEBUFFER, takeScreenFbo);
    }
}

void PollInputEvents(void)
{
#if SUPPORT_GESTURES_SYSTEM
    UpdateGestures();
#endif
    CORE.Input.Keyboard.keyPressedQueueCount = 0;
    CORE.Input.Keyboard.charPressedQueueCount = 0;
    for (int i = 0; i < MAX_TOUCH_POINTS; i++) CORE.Input.Touch.previousTouchState[i] = CORE.Input.Touch.currentTouchState[i];
    for (int i = 0; i < MAX_KEYBOARD_KEYS; i++)
    {
        CORE.Input.Keyboard.previousKeyState[i] = CORE.Input.Keyboard.currentKeyState[i];
        CORE.Input.Keyboard.keyRepeatInFrame[i] = 0;
    }

    // キーの列。同じキーが1フレームに2回変わるときは、2回目から次のフレームに回す（速く叩いても取りこぼさない）
    if (atomic_exchange(&takeKeyLost, 0))
    {
        atomic_store(&takeKeyTail, atomic_load(&takeKeyHead));
        memset(CORE.Input.Keyboard.currentKeyState, 0, sizeof(CORE.Input.Keyboard.currentKeyState));
    }
    bool changed[MAX_KEYBOARD_KEYS] = { 0 };
    for (unsigned at = atomic_load(&takeKeyTail); at != atomic_load(&takeKeyHead); atomic_store(&takeKeyTail, ++at))
    {
        int key = takeKeys[at%TAKE_KEYS].key;
        if (changed[key]) break;
        changed[key] = true;
        TakeKey(key, takeKeys[at%TAKE_KEYS].down);
    }
}

EXPORT int TakeNextTouch(TakeTouch *out)
{
    unsigned at = atomic_load(&takeTail);
    if (at == atomic_load(&takeHead)) return 0;
    *out = takeQueue[at%TAKE_QUEUE];
    atomic_store(&takeTail, at + 1);
    return 1;
}

EXPORT int TakeDroppedTouches(void) { return (int)atomic_load(&takeDropped); }

// 画面の本当の大きさ（タッチの座標はこの大きさで来る）
EXPORT void TakeWindowSize(int *width, int *height)
{
    pthread_mutex_lock(&takeLock);
    *width = takeWidth; *height = takeHeight;
    pthread_mutex_unlock(&takeLock);
}

EXPORT float TakeSafeSide(void)
{
    pthread_mutex_lock(&takeLock);
    float side = takeSafeSide;
    pthread_mutex_unlock(&takeLock);
    return side;
}

EXPORT int TakeVisible(void)
{
    pthread_mutex_lock(&takeLock);
    int visible = takeActive && !takeWasHidden;
    if (takeActive) takeWasHidden = false;
    pthread_mutex_unlock(&takeLock);
    return visible;
}

// キーを押した・離したことにする
EXPORT void TakeKey(int key, int down)
{
    if (key <= 0 || key >= MAX_KEYBOARD_KEYS) return;
    CORE.Input.Keyboard.currentKeyState[key] = down ? 1 : 0;
    if (down && CORE.Input.Keyboard.keyPressedQueueCount < MAX_KEY_PRESSED_QUEUE)
        CORE.Input.Keyboard.keyPressedQueue[CORE.Input.Keyboard.keyPressedQueueCount++] = key;
}

// タップを raylib のマウスにする（mobile/Game/TouchDrum.cs が、太鼓・タップ・なぞりを分けてから呼ぶ）
EXPORT void TakeMouse(float x, float y, int down, float wheel)
{
    CORE.Input.Mouse.previousPosition = CORE.Input.Mouse.currentPosition;
    CORE.Input.Mouse.currentPosition = (Vector2){ x, y };
    CORE.Input.Touch.currentTouchState[MOUSE_BUTTON_LEFT] = down ? 1 : 0;
    CORE.Input.Mouse.currentWheelMove = (Vector2){ 0, wheel };
}

EXPORT int TakeFlushes(void) { int n = takeFlushes; takeFlushes = 0; return n; }

// Android 版と同じ名前で呼べるように置いておく（iOS では、raylib がタッチを横取りすることは無い）
EXPORT void TakeHookTouch(void) { }
EXPORT void TakeOwnMouse(int on) { (void)on; }

// ===== raylib の決まりで要る、残りの関数 =====

bool WindowShouldClose(void) { return CORE.Window.ready ? CORE.Window.shouldClose : true; }
void ToggleFullscreen(void) { }
void ToggleBorderlessWindowed(void) { }
void MaximizeWindow(void) { }
void MinimizeWindow(void) { }
void RestoreWindow(void) { }
void SetWindowState(unsigned int flags) { (void)flags; }
void ClearWindowState(unsigned int flags) { (void)flags; }
void SetWindowIcon(Image image) { (void)image; }
void SetWindowIcons(Image *images, int count) { (void)images; (void)count; }
void SetWindowTitle(const char *title) { CORE.Window.title = title; }
void SetWindowPosition(int x, int y) { (void)x; (void)y; }
void SetWindowMonitor(int monitor) { (void)monitor; }
void SetWindowMinSize(int width, int height) { CORE.Window.screenMin.width = width; CORE.Window.screenMin.height = height; }
void SetWindowMaxSize(int width, int height) { CORE.Window.screenMax.width = width; CORE.Window.screenMax.height = height; }
void SetWindowSize(int width, int height) { (void)width; (void)height; }
void SetWindowOpacity(float opacity) { (void)opacity; }
void SetWindowFocused(void) { }
void *GetWindowHandle(void) { return NULL; }
int GetMonitorCount(void) { return 1; }
int GetCurrentMonitor(void) { return 0; }
Vector2 GetMonitorPosition(int monitor) { (void)monitor; return (Vector2){ 0, 0 }; }
int GetMonitorWidth(int monitor) { (void)monitor; return CORE.Window.display.width; }
int GetMonitorHeight(int monitor) { (void)monitor; return CORE.Window.display.height; }
int GetMonitorPhysicalWidth(int monitor) { (void)monitor; return 0; }
int GetMonitorPhysicalHeight(int monitor) { (void)monitor; return 0; }
int GetMonitorRefreshRate(int monitor)
{
    (void)monitor;
    pthread_mutex_lock(&takeLock);
    int hz = takeHz;
    pthread_mutex_unlock(&takeLock);
    return hz;
}
const char *GetMonitorName(int monitor) { (void)monitor; return "iPad"; }
Vector2 GetWindowPosition(void) { return (Vector2){ 0, 0 }; }
Vector2 GetWindowScaleDPI(void) { return (Vector2){ 1.0f, 1.0f }; }   // 大きさは全部ピクセルで扱う
void SetClipboardText(const char *text)
{
    NSString *copy = text ? [NSString stringWithUTF8String:text] : nil;
    if (copy) dispatch_async(dispatch_get_main_queue(), ^{ UIPasteboard.generalPasteboard.string = copy; });
}
const char *GetClipboardText(void) { return ""; }
Image GetClipboardImage(void) { return (Image){ 0 }; }
void ShowCursor(void) { CORE.Input.Mouse.cursorHidden = false; }
void HideCursor(void) { CORE.Input.Mouse.cursorHidden = true; }
void EnableCursor(void) { CORE.Input.Mouse.cursorHidden = false; }
void DisableCursor(void) { CORE.Input.Mouse.cursorHidden = true; }
double GetTime(void) { return (double)((unsigned long long)TakeNowNs() - CORE.Time.base)*1e-9; }
void OpenURL(const char *url)
{
    NSURL *to = url ? [NSURL URLWithString:[NSString stringWithUTF8String:url]] : nil;
    if (to) dispatch_async(dispatch_get_main_queue(), ^{ [UIApplication.sharedApplication openURL:to options:@{} completionHandler:nil]; });
}
int SetGamepadMappings(const char *mappings) { (void)mappings; return 0; }
void SetGamepadVibration(int gamepad, float left, float right, float duration) { (void)gamepad; (void)left; (void)right; (void)duration; }
void SetMousePosition(int x, int y) { CORE.Input.Mouse.previousPosition = CORE.Input.Mouse.currentPosition = (Vector2){ (float)x, (float)y }; }
void SetMouseCursor(int cursor) { (void)cursor; }
const char *GetKeyName(int key) { (void)key; return ""; }
