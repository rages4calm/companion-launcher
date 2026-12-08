/* Checks runtime/companion_input.h against the file the C# launcher writes (companion-input.golden.ini)
 * and the slug vectors the C# tests also use. Synthetic data only. Run through tests/test_runtime_header.py. */
#define _CRT_SECURE_NO_WARNINGS /* the test itself uses fopen; the header needs no such define */
#define COMPANION_INPUT_IMPLEMENTATION
#include "../../runtime/companion_input.h"

static int failures = 0, checks = 0;
#define CHECK(cond, label) do { checks++; if (!(cond)) { failures++; fprintf(stderr, "FAIL: %s\n", label); } } while (0)

static int near(float a, float b) { return fabsf(a - b) < 1e-4f; }

static void slug_vectors(const char *path)
{
    FILE *file = fopen(path, "rb");
    char line[512], out[49];
    CHECK(file != NULL, "slug vectors readable");
    if (!file) return;
    while (fgets(line, sizeof line, file)) {
        char *tab, *end;
        if (line[0] == '#' || line[0] == '\n' || line[0] == '\r') continue;
        tab = strchr(line, '\t');
        if (!tab) continue;
        *tab = 0;
        end = tab + 1 + strcspn(tab + 1, "\r\n");
        *end = 0;
        ci_slug(line, out);
        if (strcmp(out, tab + 1)) fprintf(stderr, "  slug(\"%s\") = \"%s\", expected \"%s\"\n", line, out, tab + 1);
        CHECK(!strcmp(out, tab + 1), "slug parity with the launcher");
    }
    fclose(file);
}

int main(int argc, char **argv)
{
    static ci_config cfg;
    const ci_profile *sn30, *other;
    const ci_action *a;
    float x, y;
    if (argc < 3) { fprintf(stderr, "usage: companion_input_test <golden.ini> <slug-vectors.txt>\n"); return 2; }

    CHECK(ci_load(&cfg, argv[1]) == 1 && cfg.version == 1, "golden file loads");
    CHECK(cfg.profile_count == 2 && cfg.player_count == 1, "two profiles and one player seat");

    sn30 = ci_profile_for(&cfg, 0x045e, 0x028e, "Xbox 360 Controller");
    CHECK(!strcmp(sn30->id, "device-045e-028e-xbox-360-controller"), "SN30 Pro USB (reports as Xbox 360) gets its own profile");
    CHECK(!strcmp(sn30->layout, "8bitdo-sn30pro-usb") && sn30->prompts == CI_PROMPTS_SNES, "layout and prompts read");
    CHECK(!strcmp(ci_label(sn30->prompts, 0), "B") && !strcmp(ci_label(CI_PROMPTS_XBOX, 0), "A"), "south is B for SNES prompts, A for Xbox");
    CHECK(near(sn30->left.inner, 0.2f) && near(sn30->left.outer, 0.05f) && near(sn30->left.sensitivity, 1.5f) && sn30->left.invert_y == 1 && sn30->left.invert_x == 0, "stick settings read");
    CHECK(near(sn30->trigger_deadzone, 0.1f) && near(sn30->trigger_press, 0.6f) && sn30->vibration == 40, "trigger and vibration settings read");
    a = ci_find_action(sn30, "snes.y");
    CHECK(a && a->count == 1 && a->bindings[0].control == 3 && a->bindings[0].modifier == CI_NONE, "remapped SNES Y is north on this device");
    a = ci_find_action(sn30, "hotkey.save");
    CHECK(a && a->bindings[0].control == 10 && a->bindings[0].modifier == CI_TRIGGER_LEFT, "chord: left trigger + right shoulder");
    CHECK(ci_find_action(sn30, "missing") == NULL, "unknown action is NULL");

    other = ci_profile_for(&cfg, 0x054c, 0x0ce6, "DualSense Wireless Controller");
    CHECK(!strcmp(other->id, "default") && !other->device[0], "unknown device falls back to the default profile");
    a = ci_find_action(other, "snes.y");
    CHECK(a && a->bindings[0].control == 2, "default keeps positional SNES Y (west)");
    CHECK(!strcmp(cfg.players[0].profile, sn30->id), "player 1 seat read");

    /* Same maths as StickSettings.Apply in the launcher. */
    ci_apply_stick(&other->left, 0.05f, 0.05f, &x, &y);
    CHECK(x == 0.0f && y == 0.0f, "inside the deadzone reads zero");
    ci_apply_stick(&other->left, 1.0f, 0.0f, &x, &y);
    CHECK(near(x, 1.0f) && near(y, 0.0f), "full deflection reaches 1");
    ci_apply_stick(&sn30->left, 0.5f, 0.0f, &x, &y);
    CHECK(near(x, (0.5f - 0.2f) / 0.75f * 1.5f), "deadzone rescale then sensitivity");
    ci_apply_stick(&sn30->left, 0.0f, 0.5f, &x, &y);
    CHECK(y < 0.0f, "inverted Y");
    CHECK(ci_apply_trigger(sn30, 0.1f) == 0.0f && near(ci_apply_trigger(sn30, 0.55f), 0.5f) && ci_trigger_pressed(sn30, 0.6f) && !ci_trigger_pressed(sn30, 0.59f), "trigger maths");

    CHECK(ci_parse(&cfg, "") == 0 && cfg.profile_count == 1 && !strcmp(ci_profile_for(&cfg, 1, 2, "x")->id, "default"), "empty or missing file gives usable defaults");
    CHECK(ci_load(&cfg, "this-file-does-not-exist.ini") == 0 && cfg.profile_count == 1, "missing file is not fatal");
    CHECK(ci_parse(&cfg, "[companion-input]\r\nversion=1\r\n[profile p]\r\naction.a=banana,south,left-trigger+nope\r\n") == 1
          && ci_find_action(&cfg.profiles[0], "a")->count == 1, "CRLF accepted, unknown controls skipped");

    slug_vectors(argv[2]);
    printf("{\"passed\": %s, \"checks\": %d, \"failures\": %d}\n", failures ? "false" : "true", checks, failures);
    return failures ? 1 : 0;
}
