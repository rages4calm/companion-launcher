/*
 * companion_input.h - read the Companion launcher's companion-input.ini in a game runtime.  MIT licensed.
 *
 * Single header. In exactly one C file:
 *     #define COMPANION_INPUT_IMPLEMENTATION
 *     #define COMPANION_INPUT_SDL3          (optional: SDL3 gamepad helpers)
 *     #include "companion_input.h"
 *
 * Controls are physical positions. Values equal SDL3's SDL_GamepadButton (0 = south ... 20 = touchpad);
 * 100/101 are the left/right trigger, 110-117 left/right stick directions (up, down, left, right).
 * Nothing here allocates, spawns threads or talks to the launcher: the launcher does not need to be running.
 */
#ifndef COMPANION_INPUT_H
#define COMPANION_INPUT_H

#ifdef __cplusplus
extern "C" {
#endif

#define CI_MAX_PROFILES 16
#define CI_MAX_ACTIONS 64
#define CI_MAX_BINDINGS 4
#define CI_MAX_PLAYERS 8
#define CI_TEXT 64

enum { CI_TRIGGER_LEFT = 100, CI_TRIGGER_RIGHT = 101, CI_LSTICK_UP = 110, CI_RSTICK_RIGHT = 117, CI_NONE = -1 };
typedef enum { CI_PROMPTS_AUTO, CI_PROMPTS_XBOX, CI_PROMPTS_PLAYSTATION, CI_PROMPTS_NINTENDO, CI_PROMPTS_SNES, CI_PROMPTS_GENERIC } ci_prompts;

typedef struct { int control; int modifier; } ci_binding;           /* modifier is CI_NONE unless a chord */
typedef struct { float inner, outer, sensitivity; int invert_x, invert_y; } ci_stick;
typedef struct { char id[CI_TEXT]; int count; ci_binding bindings[CI_MAX_BINDINGS]; } ci_action;
typedef struct {
    char id[CI_TEXT], name[CI_TEXT], device[CI_TEXT * 2], layout[CI_TEXT];
    ci_prompts prompts;
    ci_stick left, right;
    int swap_sticks;
    float trigger_deadzone, trigger_press;
    int vibration;                                                   /* 0 = off, 1-100 = strength */
    int action_count;
    ci_action actions[CI_MAX_ACTIONS];
} ci_profile;
typedef struct { char device[CI_TEXT * 2]; char profile[CI_TEXT]; } ci_player;
typedef struct {
    int version, profile_count, player_count;
    ci_profile profiles[CI_MAX_PROFILES];
    ci_player players[CI_MAX_PLAYERS];
} ci_config;

/* Loads path into cfg. Returns 1 on success, 0 when the file is missing or unreadable (cfg then holds defaults). */
int ci_load(ci_config *cfg, const char *path);
/* Same, from text already in memory. */
int ci_parse(ci_config *cfg, const char *text);
/* Profile for a device: its own (vendor:product:name-slug), else the default. Never NULL after a successful load. */
const ci_profile *ci_profile_for(const ci_config *cfg, unsigned short vendor, unsigned short product, const char *name);
const ci_action *ci_find_action(const ci_profile *profile, const char *action_id);
/* Radial deadzone + rescale + sensitivity + inversion; inputs and outputs are -1..1. Same math as the launcher preview. */
void ci_apply_stick(const ci_stick *stick, float x, float y, float *out_x, float *out_y);
float ci_apply_trigger(const ci_profile *profile, float value);
int ci_trigger_pressed(const ci_profile *profile, float value);
/* Label printed on a control in a prompt style ("A", "Cross"-symbol as UTF-8, "B" for SNES south...). */
const char *ci_label(ci_prompts style, int control);
/* Slug used in device keys; matches the launcher. out must hold 49 bytes. */
void ci_slug(const char *name, char *out);

#ifdef COMPANION_INPUT_SDL3
#include <SDL3/SDL.h>
const ci_profile *ci_profile_for_gamepad(const ci_config *cfg, SDL_Gamepad *pad);
int ci_control_down(const ci_profile *profile, SDL_Gamepad *pad, int control);
/* True while any binding of the action is held (chords need both controls). */
int ci_action_down(const ci_profile *profile, SDL_Gamepad *pad, const char *action_id);
/* Processed stick (swap/deadzone/sensitivity/inversion applied). stick: 0 left, 1 right. */
void ci_read_stick(const ci_profile *profile, SDL_Gamepad *pad, int stick, float *x, float *y);
/* Respects the player's vibration preference; returns 0 when off or unsupported. */
int ci_rumble(const ci_profile *profile, SDL_Gamepad *pad, float low, float high, unsigned ms);
#endif

#ifdef __cplusplus
}
#endif
#endif /* COMPANION_INPUT_H */

#ifdef COMPANION_INPUT_IMPLEMENTATION
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <math.h>

/* The MSVC CRT marks sscanf/strcpy/fopen as deprecated. Every use below is bounds-checked, so silence that here
 * only, without asking the including game to define _CRT_SECURE_NO_WARNINGS for all of its own code. */
#if defined(_MSC_VER) && !defined(__clang__)
#pragma warning(push)
#pragma warning(disable : 4996)
#elif defined(__clang__)
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wdeprecated-declarations"
#elif defined(__GNUC__)
#pragma GCC diagnostic push
#pragma GCC diagnostic ignored "-Wdeprecated-declarations"
#endif

static const char *const ci_tokens[] = {
    "south", "east", "west", "north", "back", "guide", "start", "left-stick", "right-stick", "left-shoulder", "right-shoulder",
    "dpad-up", "dpad-down", "dpad-left", "dpad-right", "misc1", "right-paddle-1", "left-paddle-1", "right-paddle-2", "left-paddle-2", "touchpad" };
static const char *const ci_stick_tokens[] = {
    "left-stick-up", "left-stick-down", "left-stick-left", "left-stick-right", "right-stick-up", "right-stick-down", "right-stick-left", "right-stick-right" };

static void ci_copy(char *dst, const char *src, size_t len, size_t cap) { if (len >= cap) len = cap - 1; memcpy(dst, src, len); dst[len] = 0; }
static int ci_eq(const char *a, size_t alen, const char *b) { return strlen(b) == alen && strncmp(a, b, alen) == 0; }

static int ci_token(const char *s, size_t n)
{
    size_t i;
    for (i = 0; i < sizeof ci_tokens / sizeof *ci_tokens; i++) if (ci_eq(s, n, ci_tokens[i])) return (int)i;
    for (i = 0; i < 8; i++) if (ci_eq(s, n, ci_stick_tokens[i])) return 110 + (int)i;
    if (ci_eq(s, n, "left-trigger")) return 100;
    if (ci_eq(s, n, "right-trigger")) return 101;
    return CI_NONE;
}

static void ci_defaults(ci_profile *p)
{
    memset(p, 0, sizeof *p);
    p->left.inner = p->right.inner = 0.10f; p->left.outer = p->right.outer = 0.02f; p->left.sensitivity = p->right.sensitivity = 1.0f;
    p->trigger_deadzone = 0.05f; p->trigger_press = 0.5f; p->vibration = 100;
}

static void ci_stick_parse(ci_stick *s, const char *v)
{
    float a = s->inner, b = s->outer, c = s->sensitivity; int x = 0, y = 0;
    if (sscanf(v, "%f,%f,%f,%d,%d", &a, &b, &c, &x, &y) >= 3) { s->inner = a; s->outer = b; s->sensitivity = c; s->invert_x = x; s->invert_y = y; }
}

static ci_prompts ci_prompt_parse(const char *v)
{
    if (!strcmp(v, "xbox")) return CI_PROMPTS_XBOX;
    if (!strcmp(v, "playstation")) return CI_PROMPTS_PLAYSTATION;
    if (!strcmp(v, "nintendo")) return CI_PROMPTS_NINTENDO;
    if (!strcmp(v, "snes")) return CI_PROMPTS_SNES;
    if (!strcmp(v, "generic")) return CI_PROMPTS_GENERIC;
    return CI_PROMPTS_AUTO;
}

static void ci_bindings_parse(ci_action *a, const char *v)
{
    a->count = 0;
    while (*v && a->count < CI_MAX_BINDINGS) {
        const char *end = strchr(v, ','), *plus;
        size_t len = end ? (size_t)(end - v) : strlen(v);
        plus = (const char *)memchr(v, '+', len);
        if (plus) {
            int m = ci_token(v, (size_t)(plus - v)), c = ci_token(plus + 1, len - (size_t)(plus - v) - 1);
            if (m != CI_NONE && c != CI_NONE) { a->bindings[a->count].control = c; a->bindings[a->count].modifier = m; a->count++; }
        } else {
            int c = ci_token(v, len);
            if (c != CI_NONE) { a->bindings[a->count].control = c; a->bindings[a->count].modifier = CI_NONE; a->count++; }
        }
        if (!end) break;
        v = end + 1;
    }
}

int ci_parse(ci_config *cfg, const char *text)
{
    ci_profile *profile = NULL; ci_player *player = NULL;
    const char *line = text;
    memset(cfg, 0, sizeof *cfg);
    ci_defaults(&cfg->profiles[0]);
    strcpy(cfg->profiles[0].id, "default"); strcpy(cfg->profiles[0].name, "Default"); strcpy(cfg->profiles[0].layout, "auto");
    while (line && *line) {
        const char *next = strchr(line, '\n');
        size_t len = next ? (size_t)(next - line) : strlen(line);
        char buf[1024];
        if (len && line[len - 1] == '\r') len--;
        ci_copy(buf, line, len, sizeof buf);
        line = next ? next + 1 : NULL;
        if (!buf[0] || buf[0] == '#' || buf[0] == ';') continue;
        if (buf[0] == '[') {
            char *close = strchr(buf, ']');
            profile = NULL; player = NULL;
            if (!close) continue;
            *close = 0;
            if (!strncmp(buf + 1, "profile ", 8)) {
                if (cfg->profile_count >= CI_MAX_PROFILES) continue;
                profile = &cfg->profiles[cfg->profile_count++];
                ci_defaults(profile);
                ci_copy(profile->id, buf + 9, strlen(buf + 9), CI_TEXT);
            } else if (!strncmp(buf + 1, "player ", 7)) {
                int seat = atoi(buf + 8);
                if (seat >= 1 && seat <= CI_MAX_PLAYERS) { player = &cfg->players[seat - 1]; if (seat > cfg->player_count) cfg->player_count = seat; }
            }
            continue;
        }
        {
            char *eq = strchr(buf, '=');
            const char *key = buf, *value;
            if (!eq) continue;
            *eq = 0; value = eq + 1;
            if (player) {
                if (!strcmp(key, "device")) ci_copy(player->device, value, strlen(value), sizeof player->device);
                else if (!strcmp(key, "profile")) ci_copy(player->profile, value, strlen(value), sizeof player->profile);
            } else if (profile) {
                if (!strcmp(key, "name")) ci_copy(profile->name, value, strlen(value), CI_TEXT);
                else if (!strcmp(key, "device")) ci_copy(profile->device, value, strlen(value), sizeof profile->device);
                else if (!strcmp(key, "layout")) ci_copy(profile->layout, value, strlen(value), CI_TEXT);
                else if (!strcmp(key, "prompts")) profile->prompts = ci_prompt_parse(value);
                else if (!strcmp(key, "left_stick")) ci_stick_parse(&profile->left, value);
                else if (!strcmp(key, "right_stick")) ci_stick_parse(&profile->right, value);
                else if (!strcmp(key, "swap_sticks")) profile->swap_sticks = atoi(value) != 0;
                else if (!strcmp(key, "triggers")) sscanf(value, "%f,%f", &profile->trigger_deadzone, &profile->trigger_press);
                else if (!strcmp(key, "vibration")) profile->vibration = atoi(value);
                else if (!strncmp(key, "action.", 7) && profile->action_count < CI_MAX_ACTIONS) {
                    ci_action *a = &profile->actions[profile->action_count++];
                    ci_copy(a->id, key + 7, strlen(key + 7), CI_TEXT);
                    ci_bindings_parse(a, value);
                }
            } else if (!strcmp(key, "version")) cfg->version = atoi(value);
        }
    }
    if (cfg->profile_count == 0) cfg->profile_count = 1;
    return cfg->version >= 1;
}

int ci_load(ci_config *cfg, const char *path)
{
    FILE *file = fopen(path, "rb");
    char *text; long size; int ok;
    if (!file) { ci_parse(cfg, ""); return 0; }
    fseek(file, 0, SEEK_END); size = ftell(file); fseek(file, 0, SEEK_SET);
    if (size < 0 || size > 1 << 20) { fclose(file); ci_parse(cfg, ""); return 0; }
    text = (char *)malloc((size_t)size + 1);
    if (!text) { fclose(file); ci_parse(cfg, ""); return 0; }
    size = (long)fread(text, 1, (size_t)size, file); text[size] = 0; fclose(file);
    ok = ci_parse(cfg, text);
    free(text);
    return ok;
}

void ci_slug(const char *name, char *out)
{
    /* lowercase ASCII letters/digits joined by single dashes, cut to 48 characters, no trailing dash */
    size_t n = 0; int dash = 0;
    for (; name && *name && n < 48; name++) {
        char c = *name;
        if (c >= 'A' && c <= 'Z') c = (char)(c - 'A' + 'a');
        if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) {
            if (dash && n) out[n++] = '-';
            if (n < 48) out[n++] = c;
            dash = 0;
        } else dash = 1;
    }
    while (n && out[n - 1] == '-') n--;
    out[n] = 0;
    if (!n) strcpy(out, "unnamed");
}

const ci_profile *ci_profile_for(const ci_config *cfg, unsigned short vendor, unsigned short product, const char *name)
{
    char key[CI_TEXT * 2], slug[49]; int i; const ci_profile *fallback = &cfg->profiles[0];
    ci_slug(name, slug);
    snprintf(key, sizeof key, "%04x:%04x:%s", vendor, product, slug);
    for (i = 0; i < cfg->profile_count; i++) {
        if (!strcmp(cfg->profiles[i].device, key)) return &cfg->profiles[i];
        if (!cfg->profiles[i].device[0] && fallback == &cfg->profiles[0]) fallback = &cfg->profiles[i];
    }
    return fallback;
}

const ci_action *ci_find_action(const ci_profile *profile, const char *action_id)
{
    int i;
    for (i = 0; i < profile->action_count; i++) if (!strcmp(profile->actions[i].id, action_id)) return &profile->actions[i];
    return NULL;
}

void ci_apply_stick(const ci_stick *s, float x, float y, float *ox, float *oy)
{
    float m = sqrtf(x * x + y * y), live, scaled, range = 1.0f - s->inner - s->outer;
    if (m <= s->inner || m == 0.0f) { *ox = *oy = 0.0f; return; }
    if (range < 1e-6f) range = 1e-6f;
    live = (m - s->inner) / range; if (live > 1.0f) live = 1.0f;
    scaled = live * s->sensitivity; if (scaled > 1.0f) scaled = 1.0f;
    *ox = x / m * scaled; *oy = y / m * scaled;
    if (s->invert_x) *ox = -*ox;
    if (s->invert_y) *oy = -*oy;
}

float ci_apply_trigger(const ci_profile *p, float v)
{
    if (v <= p->trigger_deadzone) return 0.0f;
    v = (v - p->trigger_deadzone) / (1.0f - p->trigger_deadzone);
    return v > 1.0f ? 1.0f : v;
}

int ci_trigger_pressed(const ci_profile *p, float v) { return v >= p->trigger_press; }

const char *ci_label(ci_prompts style, int c)
{
    static const char *const xbox[] = { "A", "B", "X", "Y", "View", "Xbox", "Menu", "LS", "RS", "LB", "RB" };
    static const char *const ps[] = { "\xE2\x9C\x95", "\xE2\x97\x8B", "\xE2\x96\xA1", "\xE2\x96\xB3", "Create", "PS", "Options", "L3", "R3", "L1", "R1" };
    static const char *const nin[] = { "B", "A", "Y", "X", "-", "Home", "+", "LS", "RS", "L", "R" };
    static const char *const snes[] = { "B", "A", "Y", "X", "SELECT", "Home", "START", "L3", "R3", "L", "R" };
    static const char *const gen[] = { "1", "2", "3", "4", "Select", "Home", "Start", "L3", "R3", "L1", "R1" };
    const char *const *set = style == CI_PROMPTS_XBOX ? xbox : style == CI_PROMPTS_PLAYSTATION ? ps : style == CI_PROMPTS_NINTENDO ? nin : style == CI_PROMPTS_SNES ? snes : gen;
    if (c >= 0 && c <= 10) return set[c];
    if (c >= 11 && c <= 14) { static const char *const d[] = { "Up", "Down", "Left", "Right" }; return d[c - 11]; }
    if (c == 100) return style == CI_PROMPTS_XBOX ? "LT" : style == CI_PROMPTS_NINTENDO ? "ZL" : style == CI_PROMPTS_PLAYSTATION ? "L2" : "L2";
    if (c == 101) return style == CI_PROMPTS_XBOX ? "RT" : style == CI_PROMPTS_NINTENDO ? "ZR" : style == CI_PROMPTS_PLAYSTATION ? "R2" : "R2";
    return "?";
}

#ifdef COMPANION_INPUT_SDL3
const ci_profile *ci_profile_for_gamepad(const ci_config *cfg, SDL_Gamepad *pad)
{
    return ci_profile_for(cfg, SDL_GetGamepadVendor(pad), SDL_GetGamepadProduct(pad), SDL_GetGamepadName(pad));
}

static float ci_axis(SDL_Gamepad *pad, SDL_GamepadAxis axis) { return SDL_GetGamepadAxis(pad, axis) / 32767.0f; }

void ci_read_stick(const ci_profile *p, SDL_Gamepad *pad, int stick, float *x, float *y)
{
    int source = p->swap_sticks ? !stick : stick;
    float rx = ci_axis(pad, source ? SDL_GAMEPAD_AXIS_RIGHTX : SDL_GAMEPAD_AXIS_LEFTX);
    float ry = ci_axis(pad, source ? SDL_GAMEPAD_AXIS_RIGHTY : SDL_GAMEPAD_AXIS_LEFTY);
    ci_apply_stick(stick ? &p->right : &p->left, rx, ry, x, y);
}

int ci_control_down(const ci_profile *p, SDL_Gamepad *pad, int c)
{
    if (c >= 0 && c < 100) return SDL_GetGamepadButton(pad, (SDL_GamepadButton)c);
    if (c == 100) return ci_trigger_pressed(p, ci_axis(pad, SDL_GAMEPAD_AXIS_LEFT_TRIGGER));
    if (c == 101) return ci_trigger_pressed(p, ci_axis(pad, SDL_GAMEPAD_AXIS_RIGHT_TRIGGER));
    if (c >= 110 && c <= 117) {
        float x, y; int right = c >= 114, dir = (c - 110) % 4;
        ci_read_stick(p, pad, right, &x, &y);
        return dir == 0 ? y <= -0.5f : dir == 1 ? y >= 0.5f : dir == 2 ? x <= -0.5f : x >= 0.5f;
    }
    return 0;
}

int ci_action_down(const ci_profile *p, SDL_Gamepad *pad, const char *action_id)
{
    const ci_action *a = ci_find_action(p, action_id);
    int i;
    if (!a) return 0;
    for (i = 0; i < a->count; i++)
        if (ci_control_down(p, pad, a->bindings[i].control) && (a->bindings[i].modifier == CI_NONE || ci_control_down(p, pad, a->bindings[i].modifier))) return 1;
    return 0;
}

int ci_rumble(const ci_profile *p, SDL_Gamepad *pad, float low, float high, unsigned ms)
{
    float k = p->vibration / 100.0f;
    if (p->vibration <= 0) return 0;
    return SDL_RumbleGamepad(pad, (Uint16)(SDL_clamp(low * k, 0.0f, 1.0f) * 65535), (Uint16)(SDL_clamp(high * k, 0.0f, 1.0f) * 65535), ms);
}
#endif
#if defined(_MSC_VER) && !defined(__clang__)
#pragma warning(pop)
#elif defined(__clang__)
#pragma clang diagnostic pop
#elif defined(__GNUC__)
#pragma GCC diagnostic pop
#endif
#endif /* COMPANION_INPUT_IMPLEMENTATION */
