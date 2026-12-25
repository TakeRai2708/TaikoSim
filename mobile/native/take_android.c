// raylib（Android）と C# のゲームをつなぐ部分
//   1. raylib は起動すると main() を呼ぶ → C# で登録したゲーム本体を呼ぶ
//   2. タッチの「触れた瞬間」を、時刻つきで全部ためる（raylib のタッチは1フレームに1回の状態だけなので、
//      同時押しや速い連打を取りこぼす。判定に使う時刻も無い）
#include <android/input.h>
#include <android/native_window.h>
#include <android_native_app_glue.h>
#include <stdatomic.h>
#include <stdint.h>
#include <time.h>

#define EXPORT __attribute__((visibility("default")))
#define QUEUE 256   // 2のべき乗

typedef struct { int64_t eventNs; int32_t action, id; float x, y; } TakeTouch;   // action：1 触れた・0 離した

extern struct android_app *GetAndroidApp(void);

static void (*entry)(void);
static int32_t (*raylibInput)(struct android_app *, AInputEvent *);
static TakeTouch queue[QUEUE];
static atomic_uint head, tail, dropped;

EXPORT void TakeSetEntry(void (*callback)(void)) { entry = callback; }

int main(int argc, char *argv[])
{
    (void)argc; (void)argv;
    if (entry) entry();
    return 0;
}

static void push(AInputEvent *event, size_t index, int action)
{
    unsigned at = atomic_load(&head);
    if (at - atomic_load(&tail) >= QUEUE) { atomic_fetch_add(&dropped, 1); return; }
    queue[at % QUEUE] = (TakeTouch){ AMotionEvent_getEventTime(event), action, AMotionEvent_getPointerId(event, index),
                                     AMotionEvent_getX(event, index), AMotionEvent_getY(event, index) };
    atomic_store(&head, at + 1);
}

static int32_t onInput(struct android_app *app, AInputEvent *event)
{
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
    unsigned at = atomic_load(&tail);
    if (at == atomic_load(&head)) return 0;
    *out = queue[at % QUEUE];
    atomic_store(&tail, at + 1);
    return 1;
}

EXPORT int TakeDroppedTouches(void) { return (int)atomic_load(&dropped); }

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
