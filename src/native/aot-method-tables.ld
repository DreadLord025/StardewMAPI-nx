/* Mono ARM64 AOT encodes method addresses as link-time CALL26 displacements.
 * libnx switch.ld places .data.rel.ro (where mono-aot-cross emits the AOT
 * method tables) in the RELRO data segment after .text + .rodata, which is
 * more than 128 MiB away from early .text methods for the full Stardew Valley
 * AOT set (R_AARCH64_CALL26 relocation truncated to fit). Move only the AOT
 * object method tables into a read-only output section right before .rodata so
 * every CALL26 stays within +/-128 MiB of its target in .text.
 *
 * The Makefile applies this through the -specs wrapper in
 * aot-method-tables.specs so the augmenting -T is passed before switch.ld:
 * binutils 2.45 rejects "INSERT BEFORE .rodata" when this script follows the
 * main linker script.
 *
 * The input-file pattern below matches AOT objects under an aot/obj/
 * directory, which is where stage_link.sh links them from
 * (<workdir>/build/aot/obj/*.o); a --aot-dir override must keep an aot/obj/
 * path suffix for the method tables to be moved.
 */
SECTIONS
{
    .mono_aot_method_tables (READONLY) : ALIGN(8)
    {
        */aot/obj/*.o(.data.rel.ro)
        */aot/obj/*.o(.data.rel.ro.local*)
        */aot/obj/*.o(.data.rel.ro.*)
    } :rodata
}
INSERT BEFORE .rodata;
