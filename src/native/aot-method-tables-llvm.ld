/* LLVM AOT sidecars (mono-aot-cross --llvm, *-llvm.o) keep absolute pointers
 * in .rodata: llc is invoked with -relocation-model=static because the AOT
 * flags contain `static`. A PIE NRO must relocate those pointers at load time,
 * so collect the *-llvm.o .data/.rodata inputs into a writable output section
 * placed before .data.rel.ro (same layout terrabuilder-nx uses). Putting the
 * writable input first makes ld mark the output section SHF_WRITE.
 *
 * src/native/Makefile appends this block to aot-method-tables.ld only when
 * AOT_OBJECTS contains *-llvm.o sidecars; non-LLVM links use the original
 * aot-method-tables.ld unchanged (no empty section, byte-identical layout).
 */
SECTIONS
{
    .mono_llvm_rodata : ALIGN(16)
    {
        *-llvm.o(.data .data.*)
        *-llvm.o(.rodata .rodata.*)
    } :data
}
INSERT BEFORE .data.rel.ro;
