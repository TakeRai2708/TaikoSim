// 偽の AAudio（Linux で AAudioEngine だけを試す用）。2ms ごとに音を取りに来る。fake_mode で、わざとこわす
//   0 ふつう／1 位置が進まない／2 音を取りに来ない／3 使えなくなった（エラーを知らせる）
#include <pthread.h>
#include <stdint.h>
#include <stdlib.h>
#include <time.h>
#include <unistd.h>
#define EXPORT __attribute__((visibility("default")))
typedef int (*Data)(void*, void*, void*, int);
typedef void (*Error)(void*, void*, int);
typedef struct { Data data; Error error; void* context; int sharing; } Builder;
typedef struct { Builder b; pthread_t thread; volatile int run, alive, broken, told; volatile int64_t frames, stampFrame, stampTime; } Stream;
static volatile int nextMode, opened, sharedOpened;
static Stream* volatile now;
static int64_t nano(void) { struct timespec t; clock_gettime(CLOCK_MONOTONIC, &t); return t.tv_sec * 1000000000LL + t.tv_nsec; }
static void* loop(void* p)
{
    Stream* s = p; float buffer[192]; int64_t at = nano();
    while (s->alive)
    {
        at += 2000000; int64_t left = at - nano();
        if (left > 0) usleep(left / 1000);
        if (!s->run) continue;
        if (s->broken == 3 && !s->told) { s->told = 1; s->b.error(s, s->b.context, -899); }
        if (s->broken >= 2) continue;
        s->b.data(s, s->b.context, buffer, 96);
        s->frames += 96;
        if (s->broken != 1 || !s->stampTime) { s->stampFrame = s->frames - 96 * 3; s->stampTime = nano(); }
    }
    return 0;
}
EXPORT void fake_break(int mode) { if (now) now->broken = mode; }
EXPORT void fake_next(int mode) { nextMode = mode; }   // これから開く出口も、はじめからこわれている
EXPORT int fake_opened(void) { return opened; }
EXPORT int fake_shared(void) { return sharedOpened; }
EXPORT int AAudio_createStreamBuilder(Builder** b) { *b = calloc(1, sizeof(Builder)); return 0; }
EXPORT int AAudioStreamBuilder_delete(Builder* b) { free(b); return 0; }
EXPORT void AAudioStreamBuilder_setPerformanceMode(Builder* b, int v) {}
EXPORT void AAudioStreamBuilder_setSharingMode(Builder* b, int v) { b->sharing = v; }
EXPORT void AAudioStreamBuilder_setFormat(Builder* b, int v) {}
EXPORT void AAudioStreamBuilder_setChannelCount(Builder* b, int v) {}
EXPORT void AAudioStreamBuilder_setSampleRate(Builder* b, int v) {}
EXPORT void AAudioStreamBuilder_setUsage(Builder* b, int v) {}
EXPORT void AAudioStreamBuilder_setDataCallback(Builder* b, Data f, void* c) { b->data = f; b->context = c; }
EXPORT void AAudioStreamBuilder_setErrorCallback(Builder* b, Error f, void* c) { b->error = f; }
EXPORT int AAudioStreamBuilder_openStream(Builder* b, Stream** out)
{
    Stream* s = calloc(1, sizeof(Stream)); s->b = *b; s->alive = 1; opened++; sharedOpened += b->sharing; s->broken = nextMode;
    pthread_create(&s->thread, 0, loop, s); now = s; *out = s; return 0;
}
EXPORT int AAudioStream_requestStart(Stream* s) { s->run = 1; return 0; }
EXPORT int AAudioStream_requestPause(Stream* s) { s->run = 0; return 0; }
EXPORT int AAudioStream_requestStop(Stream* s) { s->run = 0; return 0; }
EXPORT int AAudioStream_close(Stream* s) { s->alive = 0; pthread_join(s->thread, 0); if (now == s) now = 0; free(s); return 0; }
EXPORT int AAudioStream_getSampleRate(Stream* s) { return 48000; }
EXPORT int AAudioStream_getChannelCount(Stream* s) { return 2; }
EXPORT int AAudioStream_getFormat(Stream* s) { return 2; }
EXPORT int AAudioStream_getSharingMode(Stream* s) { return s->b.sharing; }
EXPORT int AAudioStream_getFramesPerBurst(Stream* s) { return 96; }
EXPORT int AAudioStream_getBufferCapacityInFrames(Stream* s) { return 1920; }
EXPORT int AAudioStream_setBufferSizeInFrames(Stream* s, int n) { return n; }
EXPORT int AAudioStream_getXRunCount(Stream* s) { return 0; }
EXPORT int AAudioStream_getTimestamp(Stream* s, int clock, int64_t* frame, int64_t* time)
{
    if (!s->stampTime) return -895;
    *frame = s->stampFrame; *time = s->stampTime; return 0;
}
