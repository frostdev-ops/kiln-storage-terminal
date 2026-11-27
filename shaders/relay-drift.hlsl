#include "kiln_hooks.hlsl"

// The linked effect's speed is its straight-line fallback velocity. user0.x
// is the fallback lifetime, so together they describe the same destination.
void relay_spawn(inout KilnSprite sprite, KilnContext context)
{
    float distance = context.play.speed * context.user0.x;
    float travelTime = 3.4f + 0.31f * distance + kiln_random_range(sprite, -0.6f, 0.85f);
    sprite.life = clamp(travelTime, 2.8f, context.user0.x);
    sprite.aux = kiln_random(sprite);
}

void relay_update(inout KilnSprite sprite, KilnContext context)
{
    float distance = context.play.speed * context.user0.x;
    float seed = sprite.aux;
    float phase = seed * 6.2831853f;
    float t = context.t;
    float envelope = sin(t * 3.1415927f);

    // Each mote hesitates and catches up at different points along the link.
    float progress = t + 0.048f * envelope * sin(t * 8.2f + phase);
    float width = min(0.95f, 0.18f + distance * 0.087f) * envelope;
    float sideways = sin(t * (7.2f + seed * 4.5f) + phase) * 0.72f
                   + sin(t * 15.7f + phase * 1.73f) * 0.28f;
    float lift = sin(t * (4.6f + seed * 5.2f) + phase * 1.37f);
    float3 flight = float3(sideways * width, progress * distance, lift * width * 0.60f);

    sprite.position = context.origin + kiln_rotate(context.rotation, flight);
    sprite.position.y += envelope * (0.24f + seed * 0.30f);
}

void relay_draw(inout KilnLook look, KilnSprite sprite, KilnContext context)
{
    // Independent soft pulses keep nearby motes from flashing in unison.
    float pulse = 0.5f + 0.5f * sin(sprite.age * (2.0f + sprite.aux * 1.8f) + sprite.aux * 23.0f);
    look.alpha *= lerp(0.63f, 1.0f, pulse);
    look.scale *= lerp(0.88f, 1.13f, sprite.aux);
}

#define KILN_SPAWN relay_spawn
#define KILN_UPDATE relay_update
#define KILN_DRAW relay_draw
#include "kiln_hooks_main.hlsl"
