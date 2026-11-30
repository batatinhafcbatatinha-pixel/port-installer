/* port_input_asio_test: the ASIO path of port_input against a driver of its own (two inputs, Int24 and Int32; two
 * Float32 outputs) that plays a 440 Hz sine into the inputs and keeps what reaches the outputs. Built with
 * PORT_INPUT_TESTING. With a driver name as argument (port_input_asio_test "Focusrite USB ASIO" [seconds]) it opens
 * that real driver instead, prints the levels of instrument 1 and the mic and plays a quiet tone to the outputs. */
#include "port_input.h"

#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <windows.h>
#pragma warning(disable : 4100)   /* the fake driver ignores most of what it is given */

extern void *(*port_input_asio_test_driver)(const char *name);

#define RATE 48000
#define BUF 128
#define PI 3.14159265358979

typedef struct { long isInput, channelNum; void *buffers[2]; } Info;
typedef struct { void (*bufferSwitch)(long, long); void (*rateChanged)(double); long (*message)(long, long, void *, double *); void *(*timeInfo)(void *, long, long); } Callbacks;
typedef struct { long channel, isInput, isActive, channelGroup, type; char name[32]; } ChannelInfo;

static struct {
    Info infos[8];
    long count;
    Callbacks *cb;
    HANDLE thread;
    volatile LONG run;
    double phase;
    float out_peak[2];
    long out_samples;
} fake;
static int32_t in_store[2][2][BUF * 4];
static float out_store[2][2][BUF];

#if defined(_M_IX86)
#define CC __fastcall
#define ATHIS void *self, void *edx_
#else
#define CC
#define ATHIS void *self
#endif

static DWORD WINAPI fake_clock(void *unused)
{
    long index = 0;
    LARGE_INTEGER freq, start, now;
    double made = 0;   /* buffers played */
    (void)unused;
    QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&start);
    while (fake.run) {
        /* as many buffers as real time asks for, like a sound card's clock */
        QueryPerformanceCounter(&now);
        if (made >= (double)(now.QuadPart - start.QuadPart) / freq.QuadPart * RATE / BUF) { Sleep(1); continue; }
        made++;
        /* inputs: a 440 Hz sine at half scale, as Int24 on channel 1 and Int32 on channel 2 */
        for (long k = 0; k < fake.count; k++) {
            Info *b = &fake.infos[k];
            if (!b->isInput) continue;
            double ph = fake.phase;
            for (int i = 0; i < BUF; i++, ph += 2 * PI * 440 / RATE) {
                double v = 0.5 * sin(ph);
                if (b->channelNum == 0) {
                    int32_t x = (int32_t)(v * 8388607.0);
                    uint8_t *p = (uint8_t *)b->buffers[index] + i * 3;
                    p[0] = (uint8_t)x; p[1] = (uint8_t)(x >> 8); p[2] = (uint8_t)(x >> 16);
                } else {
                    ((int32_t *)b->buffers[index])[i] = (int32_t)(v * 2147483647.0);
                }
            }
        }
        fake.phase = fmod(fake.phase + BUF * 2 * PI * 440 / RATE, 2 * PI);
        fake.cb->bufferSwitch(index, 1);
        for (long k = 0; k < fake.count; k++) {
            Info *b = &fake.infos[k];
            if (b->isInput) continue;
            for (int i = 0; i < BUF; i++) {
                float v = fabsf(((float *)b->buffers[index])[i]);
                int side = b->channelNum & 1;
                if (v > fake.out_peak[side]) fake.out_peak[side] = v;
            }
            if (b->channelNum == 0) fake.out_samples += BUF;
        }
        index ^= 1;
    }
    return 0;
}

static HRESULT STDMETHODCALLTYPE f_qi(void *s, const GUID *g, void **o) { (void)s; (void)g; *o = NULL; return E_NOINTERFACE; }
static ULONG STDMETHODCALLTYPE f_ref(void *s) { (void)s; return 1; }
static long CC f_init(ATHIS, void *sys) { (void)self; (void)sys; return 1; }
static void CC f_name(ATHIS, char *n) { (void)self; memcpy(n, "Fake", 5); }
static long CC f_ver(ATHIS) { (void)self; return 1; }
static void CC f_err(ATHIS, char *t) { (void)self; *t = 0; }
static long CC f_start(ATHIS) { (void)self; fake.run = 1; fake.thread = CreateThread(NULL, 0, fake_clock, NULL, 0, NULL); return 0; }
static long CC f_stop(ATHIS) { (void)self; fake.run = 0; if (fake.thread) { WaitForSingleObject(fake.thread, 2000); CloseHandle(fake.thread); fake.thread = NULL; } return 0; }
static long CC f_channels(ATHIS, long *i, long *o) { (void)self; *i = 2; *o = 2; return 0; }
static long CC f_lat(ATHIS, long *i, long *o) { (void)self; *i = *o = BUF; return 0; }
static long CC f_bufsize(ATHIS, long *mn, long *mx, long *pref, long *gran) { (void)self; *mn = 32; *mx = 1024; *pref = BUF; *gran = -1; return 0; }
static long CC f_can(ATHIS, double r) { (void)self; return r == RATE ? 0 : -995; }
static long CC f_getrate(ATHIS, double *r) { (void)self; *r = RATE; return 0; }
static long CC f_setrate(ATHIS, double r) { (void)self; return r == RATE ? 0 : -995; }
static long CC f_clocks(ATHIS, void *c, long *n) { (void)self; (void)c; *n = 0; return 0; }
static long CC f_setclock(ATHIS, long r) { (void)self; (void)r; return 0; }
static long CC f_pos(ATHIS, void *p, void *t) { (void)self; (void)p; (void)t; return -1000; }
static long CC f_chinfo(ATHIS, ChannelInfo *c)
{
    (void)self;
    c->type = c->isInput ? (c->channel == 0 ? 17 /* Int24 */ : 18 /* Int32 */) : 19 /* Float32 */;
    snprintf(c->name, 32, "%s %ld", c->isInput ? "Inst" : "Out", c->channel + 1);
    return 0;
}
static long CC f_create(ATHIS, Info *infos, long count, long size, Callbacks *cb)
{
    (void)self;
    if (size != BUF || count > 8) return -997;
    fake.count = count;
    fake.cb = cb;
    for (long k = 0; k < count; k++) {
        infos[k].buffers[0] = infos[k].isInput ? (void *)in_store[infos[k].channelNum][0] : (void *)out_store[infos[k].channelNum][0];
        infos[k].buffers[1] = infos[k].isInput ? (void *)in_store[infos[k].channelNum][1] : (void *)out_store[infos[k].channelNum][1];
        fake.infos[k] = infos[k];
    }
    return 0;
}
static long CC f_dispose(ATHIS) { (void)self; fake.count = 0; return 0; }
static long CC f_panel(ATHIS) { (void)self; return 0; }
static long CC f_future(ATHIS, long s, void *o) { (void)self; (void)s; (void)o; return -998; }
static long CC f_ready(ATHIS) { (void)self; return 0; }

static void *vtbl[] = {(void *)f_qi, (void *)f_ref, (void *)f_ref, (void *)f_init, (void *)f_name, (void *)f_ver,
                       (void *)f_err, (void *)f_start, (void *)f_stop, (void *)f_channels, (void *)f_lat,
                       (void *)f_bufsize, (void *)f_can, (void *)f_getrate, (void *)f_setrate, (void *)f_clocks,
                       (void *)f_setclock, (void *)f_pos, (void *)f_chinfo, (void *)f_create, (void *)f_dispose,
                       (void *)f_panel, (void *)f_future, (void *)f_ready};
static struct { void **v; } fake_obj = {vtbl};

static void *make_fake(const char *name) { return !strcmp(name, "Fake") ? &fake_obj : NULL; }

static int pulled;
static void pull_tone(int16_t *stereo, int frames, void *user)
{
    static double ph;
    (void)user;
    for (int i = 0; i < frames; i++, ph += 2 * PI * 300 / 32000)
        stereo[i * 2] = stereo[i * 2 + 1] = (int16_t)(0.6 * 32767 * sin(ph));
    pulled += frames;
}

static int failures;
#define CHECK(c, ...) do { if (!(c)) { failures++; printf("FAIL: " __VA_ARGS__); printf("\n"); } } while (0)

static void write_ini(const char *home, const char *body)
{
    char path[MAX_PATH];
    snprintf(path, sizeof path, "%s\\input.ini", home);
    FILE *f = fopen(path, "w");
    fputs(body, f);
    fclose(f);
}

static int real_driver(const char *name, int seconds)
{
    char home[MAX_PATH], body[512];
    GetTempPathA(sizeof home, home);
    strcat(home, "port_asio_test");
    CreateDirectoryA(home, NULL);
    SetEnvironmentVariableA("PORT_LAUNCHER_HOME", home);
    _putenv_s("PORT_LAUNCHER_HOME", home);
    snprintf(body, sizeof body, "[asio]\ndriver=%s\ninstrument1=1\nmic=2\noutput=1\n", name);
    write_ini(home, body);
    if (!port_input_asio_start(NULL)) return 1;
    printf("inputs: \"%s\" and \"%s\" at %d Hz\n", port_input_asio_channel_name(PORT_ASIO_INSTRUMENT1),
           port_input_asio_channel_name(PORT_ASIO_MIC), port_input_asio_rate());
    double ph = 0;
    for (int t = 0; t < seconds * 10; t++) {
        float in[4800], tone[4800 * 2];
        float p1 = 0, p2 = 0;
        int n1 = port_input_asio_read(PORT_ASIO_INSTRUMENT1, in, 4800, 48000);
        for (int i = 0; i < n1; i++) if (fabsf(in[i]) > p1) p1 = fabsf(in[i]);
        int n2 = port_input_asio_read(PORT_ASIO_MIC, in, 4800, 48000);
        for (int i = 0; i < n2; i++) if (fabsf(in[i]) > p2) p2 = fabsf(in[i]);
        for (int i = 0; i < 4800; i++, ph += 2 * PI * 330 / 48000) tone[i * 2] = tone[i * 2 + 1] = (float)(0.05 * sin(ph));
        port_input_asio_write(tone, 4800, 48000);
        if (t % 5 == 0) printf("instrument 1 peak %.3f (%d)   mic peak %.3f (%d)\n", p1, n1, p2, n2);
        Sleep(100);
    }
    port_input_asio_stop();
    return 0;
}

int main(int argc, char **argv)
{
    if (argc > 1) {
        int n = port_input_asio_driver_count();
        printf("%d ASIO driver(s)\n", n);
        for (int i = 0; i < n; i++) printf("  %s\n", port_input_asio_driver_name(i));
        if (strcmp(argv[1], "--list")) return real_driver(argv[1], argc > 2 ? atoi(argv[2]) : 5);
        return 0;
    }
    char home[MAX_PATH];
    GetTempPathA(sizeof home, home);
    strcat(home, "port_asio_selftest");
    CreateDirectoryA(home, NULL);
    _putenv_s("PORT_LAUNCHER_HOME", home);
    _putenv_s("PORT_INPUT_GAME_DIR", "");
    port_input_asio_test_driver = make_fake;

    /* nothing chosen: nothing runs */
    write_ini(home, "[asio]\n");
    CHECK(!port_input_asio_start(NULL), "started with no driver chosen");
    CHECK(!port_input_asio_has(PORT_ASIO_OUTPUT), "output with no driver");
    port_input_asio_stop();

    write_ini(home, "[audio]\noutput=x\n[asio]\ndriver=Fake\ninstrument1=1\nmic=2\noutput=1\nbuffer=100\n");
    CHECK(port_input_asio_start(NULL), "the fake driver did not start");
    CHECK(port_input_asio_rate() == RATE, "rate %d", port_input_asio_rate());
    CHECK(port_input_asio_has(PORT_ASIO_INSTRUMENT1) && port_input_asio_has(PORT_ASIO_MIC), "inputs missing");
    CHECK(!port_input_asio_has(PORT_ASIO_INSTRUMENT2), "instrument 2 not chosen but present");
    CHECK(!strcmp(port_input_asio_channel_name(PORT_ASIO_MIC), "Inst 2"), "mic name \"%s\"", port_input_asio_channel_name(PORT_ASIO_MIC));

    /* the inputs, read at 44100 Hz for half a second: a 440 Hz sine of 0.5 */
    static float got[2][44100];
    int have[2] = {0, 0};
    static float tone[2205 * 2];
    double ph = 0;
    for (int t = 0; t < 4000 && (have[0] < 22050 || have[1] < 22050); t++) {
        for (int s = 0; s < 2; s++) {
            int src = s ? PORT_ASIO_MIC : PORT_ASIO_INSTRUMENT1;
            if (have[s] < 22050) have[s] += port_input_asio_read(src, got[s] + have[s], 22050 - have[s] < 2205 ? 22050 - have[s] : 2205, 44100);
        }
        for (int i = 0; i < 441; i++, ph += 2 * PI * 1000 / 44100) tone[i * 2] = tone[i * 2 + 1] = (float)(0.25 * sin(ph));
        CHECK(port_input_asio_write(tone, 441, 44100) == 441, "write refused");
        Sleep(1);
    }
    for (int s = 0; s < 2; s++) {
        float peak = 0;
        int crossings = 0;
        for (int i = 1; i < have[s]; i++) {
            if (fabsf(got[s][i]) > peak) peak = fabsf(got[s][i]);
            if ((got[s][i - 1] < 0) != (got[s][i] < 0)) crossings++;
        }
        double hz = crossings / 2.0 / (have[s] / 44100.0);
        printf("input %d: %d samples, peak %.3f, %.0f Hz\n", s, have[s], peak, hz);
        CHECK(have[s] > 10000, "input %d: only %d samples", s, have[s]);
        CHECK(peak > 0.45f && peak < 0.55f, "input %d: peak %.3f", s, peak);
        CHECK(hz > 430 && hz < 450, "input %d: %.0f Hz", s, hz);
    }
    printf("output: %ld samples, peaks %.3f / %.3f\n", fake.out_samples, fake.out_peak[0], fake.out_peak[1]);
    CHECK(fake.out_peak[0] > 0.2f && fake.out_peak[0] < 0.3f && fake.out_peak[1] > 0.2f, "output peaks %.3f %.3f", fake.out_peak[0], fake.out_peak[1]);

    uint64_t played = port_input_asio_played(44100);
    printf("played %llu frames at 44100 Hz, %d waiting\n", (unsigned long long)played, port_input_asio_queued(44100));
    CHECK(played > 10000, "played %llu", (unsigned long long)played);
    CHECK(port_input_asio_queued(44100) <= 44100 / 3 + 1, "queued %d", port_input_asio_queued(44100));

    /* 16-bit mono at 22050 Hz goes through too */
    static int16_t pcm[2205];
    for (int i = 0; i < 2205; i++) pcm[i] = (int16_t)(8000 * sin(i * 2 * PI * 500 / 22050));
    CHECK(port_input_asio_write_s16(pcm, 2205, 1, 22050) == 2205, "s16 write");

    /* pulled by the interface: a 0.6 sine at 32000 Hz, asked for on the driver's thread */
    Sleep(400);   /* what was written plays out */
    fake.out_peak[0] = fake.out_peak[1] = 0;
    port_input_asio_pull_s16(pull_tone, 32000, NULL);
    Sleep(300);
    port_input_asio_pull_s16(NULL, 0, NULL);
    printf("pulled: %d frames asked, peaks %.3f / %.3f\n", pulled, fake.out_peak[0], fake.out_peak[1]);
    CHECK(pulled > 32000 / 5 && pulled < 32000, "pulled %d frames in 0.3 s", pulled);
    CHECK(fake.out_peak[0] > 0.55f && fake.out_peak[0] < 0.65f, "pulled peak %.3f", fake.out_peak[0]);
    port_input_asio_stop();
    CHECK(!port_input_asio_has(PORT_ASIO_OUTPUT), "output after stop");

    /* a channel the interface does not have, and no output: nothing to open */
    write_ini(home, "[asio]\ndriver=Fake\ninstrument1=9\noutput=0\n");
    CHECK(!port_input_asio_start(NULL), "started with no channel on the interface");
    port_input_asio_stop();

    printf(failures ? "%d failure(s)\n" : "all passed\n", failures);
    return failures != 0;
}
