        AREA    |.rodata.patterns|, DATA, READONLY, ALIGN=2
        EXPORT  pattern_blob
        EXPORT  pattern_blob_end
pattern_blob
        INCBIN  patterns.bin
pattern_blob_end
        END
