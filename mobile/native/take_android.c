// raylib（Android）と C# のゲームをつなぐ部分
//   1. raylib は起動すると main() を呼ぶ → C# で登録したゲーム本体を呼ぶ
//   2. タッチの「触れた瞬間」を、時刻つきで全部ためる（raylib のタッチは1フレームに1回の状態だけなので、
//      同時押しや速い連打を取りこぼす。判定に使う時刻も無い）
//   3. 画面の太鼓に触れたら、キーボードのキーを押したことにする（本体はキーの操作で作ってあるので）
//   raylib の中の状態（CORE）を触るため、rcore.c をここで取りこむ（rcore.c だけを別にコンパイルしない）
#include "rcore.c"
#include <android/input.h>
#include <android/native_window.h>
#include <android_native_app_glue.h>
#include <stdatomic.h>
#include <stdint.h>
#include <time.h>

#define EXPORT __attribute__((visibility("default")))
#define TAKE_QUEUE 256   // 2のべき乗

typedef struct { int64_t eventNs; int32_t action, id; float x, y; } TakeTouch;   // action：1 触れた・0 離した・2 スマホの「戻る」

static void (*takeEntry)(void);
static int32_t (*raylibInput)(struct android_app *, AInputEvent *);
static TakeTouch takeQueue[TAKE_QUEUE];
static atomic_uint takeHead, takeTail, takeDropped;

EXPORT void TakeSetEntry(void (*callback)(void)) { takeEntry = callback; }

int main(int argc, char *argv[])
{
    (void)argc; (void)argv;
    if (takeEntry) takeEntry();
    return 0;
}

static void push(AInputEvent *event, size_t index, int action)
{
    unsigned at = atomic_load(&takeHead);
    if (at - atomic_load(&takeTail) > TAKE_QUEUE - 1) { atomic_fetch_add(&takeDropped, 1); return; }
    takeQueue[at % TAKE_QUEUE] = (TakeTouch){ AMotionEvent_getEventTime(event), action, AMotionEvent_getPointerId(event, index),
                                     AMotionEvent_getX(event, index), AMotionEvent_getY(event, index) };
    atomic_store(&takeHead, at + 1);
}

// 太鼓やボタンの場所。ここから始まったタッチは、raylib に渡さない（マウスのクリックあつかいになって、後ろの画面が反応するため）
#define TAKE_BLOCKS 16
static float takeBlocks[TAKE_BLOCKS * 4];
static int takeBlockCount;
static int takeBlocked;

EXPORT void TakeSetBlocks(const float *rects, int count)
{
    takeBlockCount = count < TAKE_BLOCKS ? count : TAKE_BLOCKS;
    memcpy(takeBlocks, rects, sizeof(float) * 4 * takeBlockCount);
}

static int insideBlock(float x, float y)
{
    for (int i = 0; i < takeBlockCount; i++)
    {
        const float *r = takeBlocks + i * 4;
        if (x >= r[0] && x < r[0] + r[2] && y >= r[1] && y < r[1] + r[3]) return 1;
    }
    return 0;
}

// キーを押した・離したことにする
EXPORT void TakeKey(int key, int down)
{
    if (key <= 0 || key >= MAX_KEYBOARD_KEYS) return;
    CORE.Input.Keyboard.currentKeyState[key] = down ? 1 : 0;
    if (down && CORE.Input.Keyboard.keyPressedQueueCount < MAX_KEY_PRESSED_QUEUE)
        CORE.Input.Keyboard.keyPressedQueue[CORE.Input.Keyboard.keyPressedQueueCount++] = key;
}

static int32_t onInput(struct android_app *app, AInputEvent *event)
{
    if (AInputEvent_getType(event) == AINPUT_EVENT_TYPE_KEY && AKeyEvent_getKeyCode(event) == AKEYCODE_BACK
        && AKeyEvent_getAction(event) == AKEY_EVENT_ACTION_DOWN && AKeyEvent_getRepeatCount(event) == 0)
    {
        unsigned at = atomic_load(&takeHead);
        if (at - atomic_load(&takeTail) < TAKE_QUEUE)
        {
            takeQueue[at % TAKE_QUEUE] = (TakeTouch){ AKeyEvent_getEventTime(event), 2, -1, 0, 0 };
            atomic_store(&takeHead, at + 1);
        }
    }
    if (AInputEvent_getType(event) == AINPUT_EVENT_TYPE_MOTION)
    {
        int32_t action = AMotionEvent_getAction(event);
        size_t index = (action & AMOTION_EVENT_ACTION_POINTER_INDEX_MASK) >> AMOTION_EVENT_ACTION_POINTER_INDEX_SHIFT;
        switch (action & AMOTION_EVENT_ACTION_MASK)
        {
            case AMOTION_EVENT_ACTION_DOWN: push(event, 0, 1); break;
            case AMOTION_EVENT_ACTION_POINTER_DOWN: push(event, index, 1); break;
            case AMOTION_EVENT_ACTION_UP: push(event, 0, 0); break;
            case AMOTION_EVENT_ACTION_POINTER_UP: push(event, index, 0); break;
            case AMOTION_EVENT_ACTION_CANCEL:
                for (size_t i = 0; i < AMotionEvent_getPointerCount(event); i++) push(event, i, 0);
                break;
        }
        if ((action & AMOTION_EVENT_ACTION_MASK) == AMOTION_EVENT_ACTION_DOWN)
            takeBlocked = insideBlock(AMotionEvent_getX(event, 0), AMotionEvent_getY(event, 0));
        if (takeBlocked) return 1;
    }
    return raylibInput ? raylibInput(app, event) : 0;
}

// InitWindow のあとに呼ぶ（raylib が自分の受け取り口を登録したあと、その前に割りこむ）
EXPORT void TakeHookTouch(void)
{
    struct android_app *app = GetAndroidApp();
    if (!app || app->onInputEvent == onInput) return;
    raylibInput = app->onInputEvent;
    app->onInputEvent = onInput;
}

EXPORT int TakeNextTouch(TakeTouch *out)
{
    unsigned at = atomic_load(&takeTail);
    if (at == atomic_load(&takeHead)) return 0;
    *out = takeQueue[at % TAKE_QUEUE];
    atomic_store(&takeTail, at + 1);
    return 1;
}

EXPORT int TakeDroppedTouches(void) { return (int)atomic_load(&takeDropped); }

// 画面の本当の大きさ（タッチの座標はこの大きさで来る）
EXPORT void TakeWindowSize(int *width, int *height)
{
    struct android_app *app = GetAndroidApp();
    *width = app && app->window ? ANativeWindow_getWidth(app->window) : 0;
    *height = app && app->window ? ANativeWindow_getHeight(app->window) : 0;
}

// 画面に見えているか（手前の窓でなくても、見えていれば 1。ほかのアプリに切り替えたら 0）
EXPORT int TakeVisible(void)
{
    struct android_app *app = GetAndroidApp();
    return app && app->window && app->activityState == APP_CMD_RESUME;
}

// タッチの時刻と同じ時計（CLOCK_MONOTONIC）の今
EXPORT int64_t TakeNowNs(void)
{
    struct timespec now;
    clock_gettime(CLOCK_MONOTONIC, &now);
    return (int64_t)now.tv_sec * 1000000000 + now.tv_nsec;
}

// raylib の「ファイルを開く」は、Android ではアプリの中の素材を先に探す形になっている（--wrap=fopen）。
// 場所の文字を共有の入れ物で作るので、裏のスレッドと同時に使うと取りちがえる。ゲームは全部ふつうのファイルなので使わない
FILE *__real_fopen(const char *name, const char *mode) { return fopen(name, mode); }
