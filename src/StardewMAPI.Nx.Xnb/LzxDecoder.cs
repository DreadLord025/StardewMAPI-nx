#region HEADER
/* This file was derived from libmspack
 * (C) 2003-2004 Stuart Caie.
 * (C) 2011 Ali Scissons.
 *
 * The LZX method was created by Jonathan Forbes and Tomi Poutanen, adapted
 * by Microsoft Corporation.
 *
 * This source file is Dual licensed; meaning the end-user of this source file
 * may redistribute/modify it under the LGPL 2.1 or MS-PL licenses.
 */
#region LGPL License
/* GNU LESSER GENERAL PUBLIC LICENSE version 2.1
 * LzxDecoder is free software; you can redistribute it and/or modify it under
 * the terms of the GNU Lesser General Public License (LGPL) version 2.1
 */
#endregion
#region MS-PL License
/*
 * MICROSOFT PUBLIC LICENSE
 * This source code is subject to the terms of the Microsoft Public License (Ms-PL).
 *
 * Redistribution and use in source and binary forms, with or without modification,
 * is permitted provided that redistributions of the source code retain the above
 * copyright notices and this file header.
 *
 * Additional copyright notices should be appended to the list above.
 *
 * For details, see <http://www.opensource.org/licenses/ms-pl.html>.
 */
#endregion
/*
 * This derived work is recognized by Stuart Caie and is authorized to adapt
 * any changes made to lzxd.c in his libmspack library and will still retain
 * this dual licensing scheme. Big thanks to Stuart Caie!
 *
 * DETAILS
 * This file is a pure C# port of the lzxd.c file from libmspack, with minor
 * changes towards the decompression of XNB files. The original decompression
 * software of LZX encoded data was written by Suart Caie in his
 * libmspack/cabextract projects, which can be located at
 * http://http://www.cabextract.org.uk/
 */
#endregion

namespace StardewMAPI.Nx.Xnb;

/// <summary>
/// Managed LZX decoder for XNB payloads (window size 16, the size MonoGame's
/// <c>LzxDecoderStream</c> uses for XNB content). This is a modernized copy of MonoGame 3.8.6.1
/// <c>MonoGame.Framework/Content/LzxDecoder.cs</c>, which is itself a C# port of libmspack's
/// <c>lzxd.c</c> (dual licensed LGPL-2.1 / MS-PL; see the header above).
/// </summary>
internal sealed class LzxDecoder
{
    private static readonly byte[] ExtraBits = CreateExtraBits();
    private static readonly uint[] PositionBase = CreatePositionBase(ExtraBits);

    private readonly LzxState _state;

    /// <summary>Initializes a decoder for an LZX window of <paramref name="windowBits"/> bits (15..21).</summary>
    public LzxDecoder(int windowBits)
    {
        if (windowBits is < 15 or > 21)
        {
            throw new ArgumentOutOfRangeException(nameof(windowBits), windowBits, "LZX window size must be between 15 and 21 bits.");
        }

        uint windowSize = 1u << windowBits;
        int positionSlots = windowBits switch
        {
            20 => 42,
            21 => 50,
            _ => windowBits << 1,
        };

        var state = new LzxState
        {
            WindowSize = windowSize,
            Window = new byte[windowSize],
            WindowPosn = 0,
            R0 = 1,
            R1 = 1,
            R2 = 1,
            MainElements = (ushort)(LzxConstants.NumChars + (positionSlots << 3)),
            HeaderRead = 0,
            FramesRead = 0,
            BlockRemaining = 0,
            BlockType = LzxConstants.BlockType.Invalid,
            IntelCurpos = 0,
            IntelStarted = 0,
            PreTreeTable = new ushort[(1 << LzxConstants.PreTreeTableBits) + (LzxConstants.PreTreeMaxSymbols << 1)],
            PreTreeLen = new byte[LzxConstants.PreTreeMaxSymbols + LzxConstants.LenTableSafety],
            MainTreeTable = new ushort[(1 << LzxConstants.MainTreeTableBits) + (LzxConstants.MainTreeMaxSymbols << 1)],
            MainTreeLen = new byte[LzxConstants.MainTreeMaxSymbols + LzxConstants.LenTableSafety],
            LengthTable = new ushort[(1 << LzxConstants.LengthTableBits) + (LzxConstants.LengthMaxSymbols << 1)],
            LengthLen = new byte[LzxConstants.LengthMaxSymbols + LzxConstants.LenTableSafety],
            AlignedTable = new ushort[(1 << LzxConstants.AlignedTableBits) + (LzxConstants.AlignedMaxSymbols << 1)],
            AlignedLen = new byte[LzxConstants.AlignedMaxSymbols + LzxConstants.LenTableSafety],
        };

        Array.Fill(state.Window, (byte)0xDC);
        state.ActualSize = windowSize;
        _state = state;
    }

    /// <summary>
    /// Decodes up to <paramref name="outLen"/> bytes from <paramref name="inData"/> into
    /// <paramref name="outData"/>. Returns 0 on success and a negative value on malformed data.
    /// </summary>
    public int Decompress(Stream inData, int inLen, Stream outData, int outLen)
    {
        var bitbuf = new BitBuffer(inData);
        long startpos = inData.Position;
        long endpos = inData.Position + inLen;

        LzxState state = _state;
        byte[] window = state.Window;

        uint windowPosn = state.WindowPosn;
        uint windowSize = state.WindowSize;
        uint r0 = state.R0;
        uint r1 = state.R1;
        uint r2 = state.R2;

        int togo = outLen;
        int thisRun;
        int mainElement;
        int matchLength;
        int matchOffset;
        int lengthFooter;
        int extra;
        int verbatimBits;
        int runDest;
        int runSrc;
        int copyLength;
        int alignedBits;
        uint i;
        uint j;

        bitbuf.InitBitStream();

        /* read header if necessary */
        if (state.HeaderRead == 0)
        {
            uint intel = bitbuf.ReadBits(1);
            if (intel != 0)
            {
                // read the filesize
                i = bitbuf.ReadBits(16);
                j = bitbuf.ReadBits(16);
                state.IntelFilesize = (int)((i << 16) | j);
            }

            state.HeaderRead = 1;
        }

        /* main decoding loop */
        while (togo > 0)
        {
            /* last block finished, new block expected */
            if (state.BlockRemaining == 0)
            {
                if (state.BlockType == LzxConstants.BlockType.Uncompressed)
                {
                    if ((state.BlockLength & 1) == 1)
                    {
                        inData.ReadByte(); /* realign bitstream to word */
                    }

                    bitbuf.InitBitStream();
                }

                state.BlockType = (LzxConstants.BlockType)bitbuf.ReadBits(3);
                i = bitbuf.ReadBits(16);
                j = bitbuf.ReadBits(8);
                state.BlockRemaining = (uint)((i << 8) | j);
                state.BlockLength = state.BlockRemaining;

                switch (state.BlockType)
                {
                    case LzxConstants.BlockType.Aligned:
                        for (i = 0, j = 0; i < 8; i++)
                        {
                            j = bitbuf.ReadBits(3);
                            state.AlignedLen[i] = (byte)j;
                        }

                        if (MakeDecodeTable(LzxConstants.AlignedMaxSymbols, LzxConstants.AlignedTableBits, state.AlignedLen, state.AlignedTable) != 0)
                        {
                            return -1;
                        }

                        /* rest of aligned header is same as verbatim */
                        goto case LzxConstants.BlockType.Verbatim;

                    case LzxConstants.BlockType.Verbatim:
                        if (!ReadLengths(state.MainTreeLen, 0, 256, bitbuf)
                            || !ReadLengths(state.MainTreeLen, 256, state.MainElements, bitbuf))
                        {
                            return -1;
                        }

                        if (MakeDecodeTable(LzxConstants.MainTreeMaxSymbols, LzxConstants.MainTreeTableBits, state.MainTreeLen, state.MainTreeTable) != 0)
                        {
                            return -1;
                        }

                        if (state.MainTreeLen[0xE8] != 0)
                        {
                            state.IntelStarted = 1;
                        }

                        if (!ReadLengths(state.LengthLen, 0, LzxConstants.NumSecondaryLengths, bitbuf))
                        {
                            return -1;
                        }

                        if (MakeDecodeTable(LzxConstants.LengthMaxSymbols, LzxConstants.LengthTableBits, state.LengthLen, state.LengthTable) != 0)
                        {
                            return -1;
                        }

                        break;

                    case LzxConstants.BlockType.Uncompressed:
                        state.IntelStarted = 1; /* because we can't assume otherwise */
                        bitbuf.EnsureBits(16); /* get up to 16 pad bits into the buffer */
                        if (bitbuf.GetBitsLeft() > 16)
                        {
                            inData.Seek(-2, SeekOrigin.Current); /* and align the bitstream! */
                        }

                        byte hi;
                        byte mh;
                        byte ml;
                        byte lo;
                        lo = (byte)inData.ReadByte();
                        ml = (byte)inData.ReadByte();
                        mh = (byte)inData.ReadByte();
                        hi = (byte)inData.ReadByte();
                        r0 = (uint)(lo | (ml << 8) | (mh << 16) | (hi << 24));
                        lo = (byte)inData.ReadByte();
                        ml = (byte)inData.ReadByte();
                        mh = (byte)inData.ReadByte();
                        hi = (byte)inData.ReadByte();
                        r1 = (uint)(lo | (ml << 8) | (mh << 16) | (hi << 24));
                        lo = (byte)inData.ReadByte();
                        ml = (byte)inData.ReadByte();
                        mh = (byte)inData.ReadByte();
                        hi = (byte)inData.ReadByte();
                        r2 = (uint)(lo | (ml << 8) | (mh << 16) | (hi << 24));
                        break;

                    default:
                        return -1;
                }
            }

            /* buffer exhaustion check */
            if (inData.Position > startpos + inLen)
            {
                /* it's possible to have a file where the next run is less than
                 * 16 bits in size. In this case, the READ_HUFFSYM() macro used
                 * in building the tables will exhaust the buffer, so we should
                 * allow for this, but not allow those accidentally read bits to
                 * be used (so we check that there are at least 16 bits
                 * remaining - in this boundary case they aren't really part of
                 * the compressed data)
                 */
                if (inData.Position > startpos + inLen + 2 || bitbuf.GetBitsLeft() < 16)
                {
                    return -1;
                }
            }

            while ((thisRun = (int)state.BlockRemaining) > 0 && togo > 0)
            {
                if (thisRun > togo)
                {
                    thisRun = togo;
                }

                togo -= thisRun;
                state.BlockRemaining -= (uint)thisRun;

                /* apply 2^x-1 mask */
                windowPosn &= windowSize - 1;
                /* runs can't straddle the window wraparound */
                if ((windowPosn + thisRun) > windowSize)
                {
                    return -1;
                }

                switch (state.BlockType)
                {
                    case LzxConstants.BlockType.Verbatim:
                        while (thisRun > 0)
                        {
                            mainElement = (int)ReadHuffSym(state.MainTreeTable, state.MainTreeLen, LzxConstants.MainTreeMaxSymbols, LzxConstants.MainTreeTableBits, bitbuf);
                            if (mainElement < LzxConstants.NumChars)
                            {
                                /* literal: 0 to NUM_CHARS-1 */
                                window[windowPosn++] = (byte)mainElement;
                                thisRun--;
                            }
                            else
                            {
                                /* match: NUM_CHARS + ((slot<<3) | length_header (3 bits)) */
                                mainElement -= LzxConstants.NumChars;

                                matchLength = mainElement & LzxConstants.NumPrimaryLengths;
                                if (matchLength == LzxConstants.NumPrimaryLengths)
                                {
                                    lengthFooter = (int)ReadHuffSym(state.LengthTable, state.LengthLen, LzxConstants.LengthMaxSymbols, LzxConstants.LengthTableBits, bitbuf);
                                    matchLength += lengthFooter;
                                }

                                matchLength += LzxConstants.MinMatch;
                                matchOffset = mainElement >> 3;

                                if (matchOffset > 2)
                                {
                                    /* not repeated offset */
                                    if (matchOffset != 3)
                                    {
                                        extra = ExtraBits[matchOffset];
                                        verbatimBits = (int)bitbuf.ReadBits((byte)extra);
                                        matchOffset = (int)PositionBase[matchOffset] - 2 + verbatimBits;
                                    }
                                    else
                                    {
                                        matchOffset = 1;
                                    }

                                    /* update repeated offset LRU queue */
                                    r2 = r1;
                                    r1 = r0;
                                    r0 = (uint)matchOffset;
                                }
                                else if (matchOffset == 0)
                                {
                                    matchOffset = (int)r0;
                                }
                                else if (matchOffset == 1)
                                {
                                    matchOffset = (int)r1;
                                    r1 = r0;
                                    r0 = (uint)matchOffset;
                                }
                                else /* match_offset == 2 */
                                {
                                    matchOffset = (int)r2;
                                    r2 = r0;
                                    r0 = (uint)matchOffset;
                                }

                                runDest = (int)windowPosn;
                                thisRun -= matchLength;

                                /* copy any wrapped around source data */
                                if (windowPosn >= matchOffset)
                                {
                                    /* no wrap */
                                    runSrc = runDest - matchOffset;
                                }
                                else
                                {
                                    runSrc = runDest + ((int)windowSize - matchOffset);
                                    copyLength = matchOffset - (int)windowPosn;
                                    if (copyLength < matchLength)
                                    {
                                        matchLength -= copyLength;
                                        windowPosn += (uint)copyLength;
                                        while (copyLength-- > 0)
                                        {
                                            window[runDest++] = window[runSrc++];
                                        }

                                        runSrc = 0;
                                    }
                                }

                                windowPosn += (uint)matchLength;

                                /* copy match data - no worries about destination wraps */
                                while (matchLength-- > 0)
                                {
                                    window[runDest++] = window[runSrc++];
                                }
                            }
                        }

                        break;

                    case LzxConstants.BlockType.Aligned:
                        while (thisRun > 0)
                        {
                            mainElement = (int)ReadHuffSym(state.MainTreeTable, state.MainTreeLen, LzxConstants.MainTreeMaxSymbols, LzxConstants.MainTreeTableBits, bitbuf);
                            if (mainElement < LzxConstants.NumChars)
                            {
                                /* literal 0 to NUM_CHARS-1 */
                                window[windowPosn++] = (byte)mainElement;
                                thisRun--;
                            }
                            else
                            {
                                /* match: NUM_CHARS + ((slot<<3) | length_header (3 bits)) */
                                mainElement -= LzxConstants.NumChars;

                                matchLength = mainElement & LzxConstants.NumPrimaryLengths;
                                if (matchLength == LzxConstants.NumPrimaryLengths)
                                {
                                    lengthFooter = (int)ReadHuffSym(state.LengthTable, state.LengthLen, LzxConstants.LengthMaxSymbols, LzxConstants.LengthTableBits, bitbuf);
                                    matchLength += lengthFooter;
                                }

                                matchLength += LzxConstants.MinMatch;
                                matchOffset = mainElement >> 3;

                                if (matchOffset > 2)
                                {
                                    /* not repeated offset */
                                    extra = ExtraBits[matchOffset];
                                    matchOffset = (int)PositionBase[matchOffset] - 2;
                                    if (extra > 3)
                                    {
                                        /* verbatim and aligned bits */
                                        extra -= 3;
                                        verbatimBits = (int)bitbuf.ReadBits((byte)extra);
                                        matchOffset += verbatimBits << 3;
                                        alignedBits = (int)ReadHuffSym(state.AlignedTable, state.AlignedLen, LzxConstants.AlignedMaxSymbols, LzxConstants.AlignedTableBits, bitbuf);
                                        matchOffset += alignedBits;
                                    }
                                    else if (extra == 3)
                                    {
                                        /* aligned bits only */
                                        alignedBits = (int)ReadHuffSym(state.AlignedTable, state.AlignedLen, LzxConstants.AlignedMaxSymbols, LzxConstants.AlignedTableBits, bitbuf);
                                        matchOffset += alignedBits;
                                    }
                                    else if (extra > 0) /* extra==1, extra==2 */
                                    {
                                        /* verbatim bits only */
                                        verbatimBits = (int)bitbuf.ReadBits((byte)extra);
                                        matchOffset += verbatimBits;
                                    }
                                    else /* extra == 0 */
                                    {
                                        matchOffset = 1;
                                    }

                                    /* update repeated offset LRU queue */
                                    r2 = r1;
                                    r1 = r0;
                                    r0 = (uint)matchOffset;
                                }
                                else if (matchOffset == 0)
                                {
                                    matchOffset = (int)r0;
                                }
                                else if (matchOffset == 1)
                                {
                                    matchOffset = (int)r1;
                                    r1 = r0;
                                    r0 = (uint)matchOffset;
                                }
                                else /* match_offset == 2 */
                                {
                                    matchOffset = (int)r2;
                                    r2 = r0;
                                    r0 = (uint)matchOffset;
                                }

                                runDest = (int)windowPosn;
                                thisRun -= matchLength;

                                /* copy any wrapped around source data */
                                if (windowPosn >= matchOffset)
                                {
                                    /* no wrap */
                                    runSrc = runDest - matchOffset;
                                }
                                else
                                {
                                    runSrc = runDest + ((int)windowSize - matchOffset);
                                    copyLength = matchOffset - (int)windowPosn;
                                    if (copyLength < matchLength)
                                    {
                                        matchLength -= copyLength;
                                        windowPosn += (uint)copyLength;
                                        while (copyLength-- > 0)
                                        {
                                            window[runDest++] = window[runSrc++];
                                        }

                                        runSrc = 0;
                                    }
                                }

                                windowPosn += (uint)matchLength;

                                /* copy match data - no worries about destination wraps */
                                while (matchLength-- > 0)
                                {
                                    window[runDest++] = window[runSrc++];
                                }
                            }
                        }

                        break;

                    case LzxConstants.BlockType.Uncompressed:
                    {
                        if ((inData.Position + thisRun) > endpos)
                        {
                            return -1;
                        }

                        byte[] tempBuffer = new byte[thisRun];
                        inData.ReadExactly(tempBuffer, 0, thisRun);
                        tempBuffer.CopyTo(window, (int)windowPosn);
                        windowPosn += (uint)thisRun;
                        break;
                    }

                    default:
                        return -1;
                }
            }
        }

        if (togo != 0)
        {
            return -1;
        }

        int startWindowPos = (int)windowPosn;
        if (startWindowPos == 0)
        {
            startWindowPos = (int)windowSize;
        }

        startWindowPos -= outLen;
        if (startWindowPos < 0 || outLen > (int)windowSize)
        {
            return -1;
        }

        outData.Write(window, startWindowPos, outLen);

        state.WindowPosn = windowPosn;
        state.R0 = r0;
        state.R1 = r1;
        state.R2 = r2;

        /* Intel E8 translation is a post-pass that MonoGame's decoder never implemented (the frame is already
         * decoded). The runtime LzxDecoderStream ignores the returned rc, so accept the frame like it does. */
        if (state.FramesRead++ < 32768 && state.IntelFilesize != 0)
        {
            state.IntelCurpos += outLen;
        }

        return 0;
    }

    private static byte[] CreateExtraBits()
    {
        var extraBits = new byte[52];
        for (int i = 0, j = 0; i <= 50; i += 2)
        {
            extraBits[i] = extraBits[i + 1] = (byte)j;
            if (i != 0 && j < 17)
            {
                j++;
            }
        }

        return extraBits;
    }

    private static uint[] CreatePositionBase(byte[] extraBits)
    {
        var positionBase = new uint[51];
        for (int i = 0, j = 0; i <= 50; i++)
        {
            positionBase[i] = (uint)j;
            j += 1 << extraBits[i];
        }

        return positionBase;
    }

    private static int MakeDecodeTable(uint nsyms, uint nbits, byte[] length, ushort[] table)
    {
        ushort sym;
        uint leaf;
        byte bitNum = 1;
        uint fill;
        uint pos = 0; /* the current position in the decode table */
        uint tableMask = 1u << (int)nbits;
        uint bitMask = tableMask >> 1; /* don't do 0 length codes */
        uint nextSymbol = bitMask; /* base of allocation for long codes */

        Array.Clear(table, 0, table.Length);

        /* fill entries for codes short enough for a direct mapping */
        while (bitNum <= nbits)
        {
            for (sym = 0; sym < nsyms; sym++)
            {
                if (length[sym] == bitNum)
                {
                    leaf = pos;

                    if ((pos += bitMask) > tableMask)
                    {
                        return 1; /* table overrun */
                    }

                    /* fill all possible lookups of this symbol with the symbol itself */
                    fill = bitMask;
                    while (fill-- > 0)
                    {
                        table[leaf++] = sym;
                    }
                }
            }

            bitMask >>= 1;
            bitNum++;
        }

        /* if there are any codes longer than nbits */
        if (pos != tableMask)
        {
            /* clear the remainder of the table */
            for (sym = (ushort)pos; sym < tableMask; sym++)
            {
                table[sym] = 0;
            }

            /* give ourselves room for codes to grow by up to 16 more bits */
            pos <<= 16;
            tableMask <<= 16;
            bitMask = 1 << 15;

            while (bitNum <= 16)
            {
                for (sym = 0; sym < nsyms; sym++)
                {
                    if (length[sym] == bitNum)
                    {
                        leaf = pos >> 16;
                        for (fill = 0; fill < bitNum - nbits; fill++)
                        {
                            if (leaf >= (uint)table.Length)
                            {
                                return 1;
                            }

                            /* if this path hasn't been taken yet, 'allocate' two entries */
                            if (table[leaf] == 0)
                            {
                                uint next = nextSymbol << 1;
                                if (next + 1 >= (uint)table.Length)
                                {
                                    return 1;
                                }

                                table[next] = 0;
                                table[next + 1] = 0;
                                table[leaf] = (ushort)(nextSymbol++);
                            }

                            /* follow the path and select either left or right for next bit */
                            leaf = (uint)(table[leaf] << 1);
                            if (((pos >> (int)(15 - fill)) & 1) == 1)
                            {
                                leaf++;
                            }
                        }

                        if (leaf >= (uint)table.Length)
                        {
                            return 1;
                        }

                        table[leaf] = sym;

                        if ((pos += bitMask) > tableMask)
                        {
                            return 1;
                        }
                    }
                }

                bitMask >>= 1;
                bitNum++;
            }
        }

        /* full table? */
        if (pos == tableMask)
        {
            return 0;
        }

        /* either erroneous table, or all elements are 0 - let's find out. */
        for (sym = 0; sym < nsyms; sym++)
        {
            if (length[sym] != 0)
            {
                return 1;
            }
        }

        return 0;
    }

    private bool ReadLengths(byte[] lens, uint first, uint last, BitBuffer bitbuf)
    {
        LzxState state = _state;
        uint x;
        uint y;
        int z;

        for (x = 0; x < 20; x++)
        {
            y = bitbuf.ReadBits(4);
            state.PreTreeLen[x] = (byte)y;
        }

        if (MakeDecodeTable(LzxConstants.PreTreeMaxSymbols, LzxConstants.PreTreeTableBits, state.PreTreeLen, state.PreTreeTable) != 0)
        {
            return false;
        }

        for (x = first; x < last;)
        {
            z = (int)ReadHuffSym(state.PreTreeTable, state.PreTreeLen, LzxConstants.PreTreeMaxSymbols, LzxConstants.PreTreeTableBits, bitbuf);
            if (z == 17)
            {
                y = bitbuf.ReadBits(4);
                y += 4;
                while (y-- != 0)
                {
                    lens[x++] = 0;
                }
            }
            else if (z == 18)
            {
                y = bitbuf.ReadBits(5);
                y += 20;
                while (y-- != 0)
                {
                    lens[x++] = 0;
                }
            }
            else if (z == 19)
            {
                y = bitbuf.ReadBits(1);
                y += 4;
                z = (int)ReadHuffSym(state.PreTreeTable, state.PreTreeLen, LzxConstants.PreTreeMaxSymbols, LzxConstants.PreTreeTableBits, bitbuf);
                z = lens[x] - z;
                if (z < 0)
                {
                    z += 17;
                }

                while (y-- != 0)
                {
                    lens[x++] = (byte)z;
                }
            }
            else
            {
                z = lens[x] - z;
                if (z < 0)
                {
                    z += 17;
                }

                lens[x++] = (byte)z;
            }
        }

        return true;
    }

    private static uint ReadHuffSym(ushort[] table, byte[] lengths, uint nsyms, uint nbits, BitBuffer bitbuf)
    {
        uint i, j;
        bitbuf.EnsureBits(16);
        if ((i = table[bitbuf.PeekBits((byte)nbits)]) >= nsyms)
        {
            j = 1u << (int)((sizeof(uint) * 8) - nbits);
            do
            {
                if (i >= (uint)table.Length)
                {
                    return 0;
                }

                j >>= 1;
                i <<= 1;
                i |= (bitbuf.GetBuffer() & j) != 0 ? 1u : 0u;
                if (j == 0 || i >= (uint)table.Length)
                {
                    return 0;
                }
            }
            while ((i = table[i]) >= nsyms);
        }

        j = lengths[i];
        bitbuf.RemoveBits((byte)j);

        return i;
    }

    private sealed class BitBuffer
    {
        private readonly Stream _byteStream;
        private uint _buffer;
        private byte _bitsLeft;

        public BitBuffer(Stream stream)
        {
            _byteStream = stream;
            InitBitStream();
        }

        public void InitBitStream()
        {
            _buffer = 0;
            _bitsLeft = 0;
        }

        public void EnsureBits(byte bits)
        {
            while (_bitsLeft < bits)
            {
                int lo = (byte)_byteStream.ReadByte();
                int hi = (byte)_byteStream.ReadByte();
                _buffer |= (uint)(((hi << 8) | lo) << (32 - 16 - _bitsLeft));
                _bitsLeft += 16;
            }
        }

        public uint PeekBits(byte bits) => _buffer >> (32 - bits);

        public void RemoveBits(byte bits)
        {
            _buffer <<= bits;
            _bitsLeft -= bits;
        }

        public uint ReadBits(byte bits)
        {
            uint ret = 0;

            if (bits > 0)
            {
                EnsureBits(bits);
                ret = PeekBits(bits);
                RemoveBits(bits);
            }

            return ret;
        }

        public uint GetBuffer() => _buffer;

        public byte GetBitsLeft() => _bitsLeft;
    }

    private sealed class LzxState
    {
        public uint R0;
        public uint R1;
        public uint R2;
        public ushort MainElements;
        public int HeaderRead;
        public LzxConstants.BlockType BlockType;
        public uint BlockLength;
        public uint BlockRemaining;
        public uint FramesRead;
        public int IntelFilesize;
        public int IntelCurpos;
        public int IntelStarted;

        public required ushort[] PreTreeTable;
        public required byte[] PreTreeLen;
        public required ushort[] MainTreeTable;
        public required byte[] MainTreeLen;
        public required ushort[] LengthTable;
        public required byte[] LengthLen;
        public required ushort[] AlignedTable;
        public required byte[] AlignedLen;

        public uint ActualSize;
        public required byte[] Window;
        public uint WindowSize;
        public uint WindowPosn;
    }

    private static class LzxConstants
    {
        public const ushort MinMatch = 2;
        public const ushort MaxMatch = 257;
        public const ushort NumChars = 256;
        public const ushort NumPrimaryLengths = 7;
        public const ushort NumSecondaryLengths = 249;

        public const ushort PreTreeMaxSymbols = 20;
        public const ushort PreTreeTableBits = 6;
        public const ushort MainTreeMaxSymbols = NumChars + (50 * 8);
        public const ushort MainTreeTableBits = 12;
        public const ushort LengthMaxSymbols = NumSecondaryLengths + 1;
        public const ushort LengthTableBits = 12;
        public const ushort AlignedMaxSymbols = 8;
        public const ushort AlignedTableBits = 7;

        public const ushort LenTableSafety = 64;

        public enum BlockType
        {
            Invalid = 0,
            Verbatim = 1,
            Aligned = 2,
            Uncompressed = 3,
        }
    }
}
