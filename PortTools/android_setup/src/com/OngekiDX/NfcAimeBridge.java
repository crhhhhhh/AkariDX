package com.OngekiDX;

import android.app.Activity;
import android.content.Context;
import android.nfc.NfcAdapter;
import android.nfc.Tag;
import android.nfc.tech.IsoDep;
import android.nfc.tech.MifareClassic;
import android.nfc.tech.NfcF;
import android.os.Build;
import android.os.Bundle;
import android.os.VibrationEffect;
import android.os.Vibrator;
import android.util.Log;

import java.util.concurrent.atomic.AtomicReference;

/**
 * On-demand Android NFC Reader Bridge for:
 *   1. SEGA Aime / Banapassport (MIFARE Classic Sector 0 Block 2 -> 20-digit BCD Access Code)
 *   2. Amusement IC / AIC (FeliCa Lite-S SPAD0 Block 0 Service 0x000B -> S-box decrypt -> real printed 20-digit 5xxx Access Code)
 *      with fallback to FeliCa IDm lookup for non-AIC FeliCa cards
 *   3. China T-Union Transit Card / 全国交通联合卡 (IsoDep AID A000000632010105 -> SFI 0x15 card no., left-padded with '0' to 20 digits)
 *
 * Strictly on-demand:
 * - ONLY activates NfcAdapter.enableReaderMode() when the game is actively polling for a card
 *   (AimeUnit_start) or when the user opens SET -> Network/Aime.
 * - Immediately calls disableReaderMode() during song select, gameplay (33_PlayMusic), and background
 *   so there is ZERO RF polling, ZERO binder overhead, and ZERO FPS impact while playing!
 */
public final class NfcAimeBridge {
    private static final String TAG = "OngekiNFC";

    // Public SEGA Aime MIFARE Classic KeyB ("WCCFv2") and Banapassport KeyA
    private static final byte[] KEY_AIME = new byte[] { 0x57, 0x43, 0x43, 0x46, 0x76, 0x32 };
    private static final byte[] KEY_BANA = new byte[] { 0x60, (byte) 0x90, (byte) 0xD0, 0x06, 0x32, (byte) 0xF5 };

    // China T-Union (全国交通联合 / MOT Electronic Purse) SELECT AID A000000632010105
    private static final byte[] APDU_SELECT_TUNION = new byte[] {
        0x00, (byte) 0xA4, 0x04, 0x00, 0x08,
        (byte) 0xA0, 0x00, 0x00, 0x06, 0x32, 0x01, 0x01, 0x05
    };
    // READ BINARY SFI 0x15 (P1 = 0x80 | 0x15 = 0x95), offset 0x00, Le = 0x1E (30 bytes)
    private static final byte[] APDU_READ_SFI15_30 = new byte[] {
        0x00, (byte) 0xB0, (byte) 0x95, 0x00, 0x1E
    };
    private static final byte[] APDU_READ_SFI15_ALL = new byte[] {
        0x00, (byte) 0xB0, (byte) 0x95, 0x00, 0x00
    };

    // Amusement IC SPAD0 Inverse S-Box tables (0..7 iterative, 8 final unmask; public arcade-docs spec)
    private static final String[] AIC_SBOX_INV_HEX = new String[] {
        "243cba36e385a4d0934373b9706ec9f1100e9b2c97e70b636c2920fe86f3e1f5f69fb616047b8fabb1392a1beb5ca8ac3811125f893e7dcaec53db6d1ed281789646fff9541c287a4fd3c0dcc16af2bccb57fd4ae4f0b2c79540625241e2ad49a6b51f02c8da92e5b0c564764821de0f45584cdfa784cfd5154e27806b7ffc44714722dd300ca13be037a03523903274bf8dc2ead650bbd9c483b43168558b5df47218b7eff7982d010361cc0a8e1300e814af095175a52f1d0d658acd66073d05d84be99d997c91d1b819c32b426988c679173a4d5ba25afb253fbdf8edcee687a326a92ebe94087e67608c9c5e6fb39e06fa82aeee5977d71a9a34d456aa33",
        "f9817c00b93037d590516ef0b206fbcd39145ff81bc74a82708c921deac34ec812e6b610d32f95842542a572e58f55ef86a253aeed262047de786828e445cc35bc3ebb8ec0be34afa60964017b44f5f3b13fa4b33280c94f6f40bf214c74e1115eeb3d712e9d6275d41648771367ad6b5d0787f7a89a59768b9b1ed8eeaae9992dc597f1a783fccadcbab84be88917050ba06523d1ce3603d7e0f291df0e9c2c0d66d673585cb40a4dc23bd2b7e2ac33db6027bd56432404028d7d7ff6b5f4fddd5bec79c4221fa18854e71998947e31a329e35acb6ab0cf6d936c7a08a93c1cd06350c68538c14149ab61522a9fd9181a57462b69dafaff0f15963a8afe9e0c",
        "11a29ac394a051015bf7d130ee1f06d57767d3c16ee76a1aa48e9f6566d60c2dc6e469b7565a5760fc791ee11652f007d0cdca78c98bb38827f6e0c084cf2fa304008040a7fa759d4b89462228373413ff20b4da08266c8ff25d7b735c4c9071418a9ebb12e8556d2a254aafbd9519a531baadd9c5a66b83c4b6a9ccf9a1b17adcc7db2e7e7f8d4e620f0339fdb8d418c2ec6102531c3b7dbc1d59f58c98f16f9385f82c74d85e4d97ab87820a21425f0d5833443adde9fb5047c8d7819be51b1754862beff429320e7c2315ebe63c35e296683f0b43cede9cbe4f457276b510e3df92d2a84891b9acbf49b2996470eaf33e6314aeedaa24fe3dcbb009383605",
        "c4f02849554af5fd75af2069c843866bc9a8c6544cdd025be89b597734d7c0515ff37ed4f19081ce198a7833cd978cd66a4b8fa480dc1a1714c5078766ad9d85b2f88d98df3e1f3f645840ac6c5c085d53baffd2a92c25abe432389af9cbc29167d0e322292d9248b40e9905a36f0a15efd5104fd8f600e6462b31578394ae03eb8e1324a11e5ed126d9a7ca366e7137eeb1fa7c7606b823be21bc9ec1da7a3b62277bb0e56318827f0feda02a9cbf11bde0880d3a795256f7b6d309161b70b342602f1ca29f72124547bbe10b018b1ddeec0c4ee9cfcc9574f4a593c7db4dfb3565fee739b5ea96c304414484fc6d30e2f268b7897d733db95a50a63c61aa2e",
        "1a599cadc8e41154ed370f3ae65f3c4bb81589b1e8da697791568bdb0624cf18f8b087df8c35cb86539da4664a7a710a4838ffdc8320ce9832f6d7af705e738a14721ec129790708e94346d02fde2a4f3d2c50b375fc0b64ae317b61a530a093d2bec255ba6cf36268fdac3b95491f6bb485f7a603ec6e9a81090c6aee9e4ef0ab2d7ea1e1bbc9bc41f2fa2e1bdd2734d36004b501d640f9d50247d9d8e08f2bfbb7c5eb5716e5788df400cd8239c696bdbfe336450e261d63e7843eb69b22a3f58e236dc3997d9097102580d44ce274ccb25c33c7ea05123f51a8fef11c42cad176286f92a767a919a2445baaef587f21c08865b95d4d0d5ac413527c9f9417",
        "c72b82615bd09684d34a70a19b59339fc02014532917c50bc97b97020d3a1e7c3f6b52e8753df6e40c8a4fc35f2665733123284874aaa73609b1e291045122fc08a605a4f1121c19eb4037c2a0411dd4dc07438f47afd12e98ab01baf06668acf9e769b6cb8d78871503d5dfa31a9d6aea2f944e9e42d7b83892d8bbdedd9abcb04c79f4583ee98381ffe355fd5db2ef9c6d549960da3becfa11d6c42aed4bae13bfb9068be01f7f5aad90390ff3bd466c2cf2f8fed9e6720e89be5ec6a8cff5577e8cb7e1887ac81b18db6f35d216326463a58ef7b47695867de5a95c8500c1934dfb30a2b5253410773c67712d4445560a50b3cd6280ce214924caee276ecc",
        "a5b06db251551fbf3e8ddd1992ea1bbd326529a48967b1906800da0da65954f210142f45e03b23fad750ac93e643010a5c78709846a97bf395072ad374b33fa36082394e3448c01cf6c291644d3cf89d359a94e37af0f96eb912b8042d02281385728087db2bf14f26a2e1497e9ccca7b6a0d09b3677ad8b6b4a031d058a064bafe531b5d4c60c66ba83fd090fae71b76fdc41e8178e407f6230ffa88425fb16ce3744ab991eeb183a47f75f81cfed582c6cfe9e57539720ca791a5a88f5699fe7d90ebe42df56e44c22aa730b15c5eefcc7d6cbcd8ce27621e9d1ecc87dd88f617c2ebcdeb475d2c4633da15e5d6a0824c927bbef33865bd5385211f4c396c1",
        "345adb2c5957122b30c2a092bfedbc45de279b96d3e6c5ebd8244ba421cca8d6ce3cbab109e0d732664a831d19ca89670f420771e9bb445e8517c4ae9c3f6b78e76d02a7fe33e3d90a7deaf118877b6203795223003e25b9dd16683b1f90a62ac629918a9def1e8476ee4f39fb111b0b93ad49b705e14dcbe838d055f2f70d8b65cdfad49ec9814e14c826b6f9aaf580f86a98ab58f3b88eb5974372a2da64c1405c13b0e5bd089f1c7e8f06be6e501a2f37a1fc102e705304206348e2fd6f7a7561b3353acf5b888251d247a5a9746c31947c9ac0ec150e28012dc3f0b4e48ddcac3d5f86c79522f4b2a35446d1778c0cffaf565d36697f994cd56073df41f6",
        "04da79631ebdeae30b652501cda992ed187557308903096adcc798a450911fb10c778566ca121c67c2e01783599dd5228256a89fc66048b311fca328fb06dd5dba297a4fe8fee910cbf3937b6c6954e744a2841d8dcefffa1a879074a1f814aabcc0cf31b4d9bfd85e262dd0e43f19d68c2fab3958726edf3be63cb66288de40b28f9b7c9543d19eac9cd423e10e4b5333462013341b97f7f1c3614a6f5a217f702e554105c5d776e52715ec425c4d78358befd2eeb5beae023ad35fc424f0f9514eeb000ffdaf3ec19a528681807ef62bccb97d68f2ad99a7072c7338b06bb78e71a0f43da60d37db0a473616966d322a5be24594f5a54cc88a4964bb08c9b8"
    };
    private static byte[][] sAicSboxInv = null;

    private static volatile boolean sReaderActive = false;
    private static volatile long sLastScanMs = 0L;
    private static final AtomicReference<String> sPendingScan = new AtomicReference<String>(null);

    private NfcAimeBridge() { }

    private static synchronized byte[][] getAicSboxInv() {
        if (sAicSboxInv == null) {
            byte[][] tbl = new byte[9][256];
            for (int t = 0; t < 9; t++) {
                String h = AIC_SBOX_INV_HEX[t];
                for (int i = 0; i < 256; i++) {
                    tbl[t][i] = (byte) Integer.parseInt(h.substring(i * 2, i * 2 + 2), 16);
                }
            }
            sAicSboxInv = tbl;
        }
        return sAicSboxInv;
    }

    public static boolean isNfcSupported(Activity act) {
        if (act == null) return false;
        try {
            return NfcAdapter.getDefaultAdapter(act) != null;
        } catch (Throwable t) {
            return false;
        }
    }

    public static boolean isNfcEnabled(Activity act) {
        if (act == null) return false;
        try {
            NfcAdapter adapter = NfcAdapter.getDefaultAdapter(act);
            return adapter != null && adapter.isEnabled();
        } catch (Throwable t) {
            return false;
        }
    }

    public static String pollLastScan() {
        return sPendingScan.getAndSet(null);
    }

    public static void clearPendingScan() {
        sPendingScan.set(null);
    }

    public static void setReaderActive(final Activity act, final boolean active) {
        if (act == null) return;
        if (sReaderActive == active) return;
        sReaderActive = active;

        act.runOnUiThread(new Runnable() {
            @Override
            public void run() {
                try {
                    NfcAdapter adapter = NfcAdapter.getDefaultAdapter(act);
                    if (adapter == null) {
                        sReaderActive = false;
                        return;
                    }
                    if (active) {
                        if (!adapter.isEnabled()) {
                            sReaderActive = false;
                            return;
                        }
                        int flags = NfcAdapter.FLAG_READER_NFC_A
                                | NfcAdapter.FLAG_READER_NFC_F
                                | NfcAdapter.FLAG_READER_NFC_B
                                | NfcAdapter.FLAG_READER_SKIP_NDEF_CHECK;
                        Bundle extras = new Bundle();
                        extras.putInt(NfcAdapter.EXTRA_READER_PRESENCE_CHECK_DELAY, 250);
                        adapter.enableReaderMode(act, new NfcAdapter.ReaderCallback() {
                            @Override
                            public void onTagDiscovered(Tag tag) {
                                handleTag(act, tag);
                            }
                        }, flags, extras);
                        Log.i(TAG, "NFC ReaderMode ENABLED (card poll active)");
                    } else {
                        adapter.disableReaderMode(act);
                        Log.i(TAG, "NFC ReaderMode DISABLED (zero overhead during gameplay)");
                    }
                } catch (Throwable t) {
                    Log.w(TAG, "setReaderActive(" + active + ") failed: " + t.getMessage());
                    if (active) sReaderActive = false;
                }
            }
        });
    }

    private static void handleTag(Activity act, Tag tag) {
        if (tag == null) return;
        long now = System.currentTimeMillis();
        if (now - sLastScanMs < 900L) return; // debounce rapid re-reads

        try {
            // 1. Classic SEGA Aime / Banapassport (MIFARE Classic Sector 0 Block 2 -> 20-digit BCD Access Code)
            MifareClassic mfc = MifareClassic.get(tag);
            if (mfc != null) {
                String code = readMifareAimeAccessCode(mfc);
                if (code != null) {
                    sLastScanMs = now;
                    vibrateShort(act);
                    Log.i(TAG, "Read MIFARE Aime AccessCode OK");
                    sPendingScan.set("AIME|" + code + "|MIFARE Aime");
                    return;
                }
            }

            // 2. Modern Amusement IC (FeliCa Lite-S SPAD0 -> real printed 20-digit 5xxx Access Code!)
            //    Falls back to FeliCa IDm lookup only for non-AIC FeliCa cards.
            NfcF nfcF = NfcF.get(tag);
            if (nfcF != null) {
                byte[] idm = tag.getId();
                byte[] pmm = nfcF.getManufacturer();
                if (idm != null && idm.length == 8) {
                    String aicCode = readAmusementIcAccessCode(nfcF, idm);
                    if (aicCode != null) {
                        sLastScanMs = now;
                        vibrateShort(act);
                        Log.i(TAG, "Read Amusement IC printed AccessCode OK");
                        sPendingScan.set("AIME|" + aicCode + "|Amusement IC");
                        return;
                    }
                    String idmHex = toHex(idm);
                    String pmmHex = (pmm != null && pmm.length == 8) ? toHex(pmm) : "0000000000000000";
                    sLastScanMs = now;
                    vibrateShort(act);
                    Log.i(TAG, "Read FeliCa IDm OK (non-AIC fallback)");
                    sPendingScan.set("FELICA|" + idmHex + "|" + pmmHex + "|FeliCa");
                    return;
                }
            }

            // 3. China T-Union Transit Card / 全国交通联合卡 (IsoDep AID A000000632010105 -> SFI 0x15 bytes 10..19, pad '0' to 20 digits)
            IsoDep isoDep = IsoDep.get(tag);
            if (isoDep != null) {
                String code = readChinaTUnionAccessCode(isoDep);
                if (code != null) {
                    sLastScanMs = now;
                    vibrateShort(act);
                    Log.i(TAG, "Read China T-Union card number OK");
                    sPendingScan.set("AIME|" + code + "|交通联合卡");
                    return;
                }
            }

            // Ignore unrelated NFC tags (no generic UID hash fallback)
            Log.d(TAG, "Ignored non-Aime / non-T-Union NFC tag");
        } catch (Throwable t) {
            Log.w(TAG, "handleTag error: " + t.getMessage());
        }
    }

    /**
     * Reads the real printed 20-digit Access Code (e.g. 501... / 500... / 510... / 520... / 530...)
     * directly from FeliCa Lite-S SPAD0 (Service 0x000B, Block 0x8000) and decrypts the Amusement IC S-box cipher.
     */
    private static String readAmusementIcAccessCode(NfcF nfcF, byte[] initialIdm) {
        try {
            nfcF.setTimeout(1500);
            nfcF.connect();

            byte[] spad0 = readFeliCaBlock0(nfcF, initialIdm);
            if (spad0 == null) {
                // Multi-system FeliCa fallback: poll explicitly for FeliCa Lite-S System Code 0x88B4
                byte[] pollCmd = new byte[] { 0x06, 0x00, (byte) 0x88, (byte) 0xB4, 0x01, 0x00 };
                byte[] pollResp = nfcF.transceive(pollCmd);
                if (pollResp != null && pollResp.length >= 18 && (pollResp[1] & 0xFF) == 0x01) {
                    byte[] sysIdm = new byte[8];
                    System.arraycopy(pollResp, 2, sysIdm, 0, 8);
                    spad0 = readFeliCaBlock0(nfcF, sysIdm);
                }
            }
            if (spad0 == null) return null;

            byte[] dec = decryptAicSpad0(spad0);
            // Decrypted SPAD0 (16 bytes):
            //   [0]     = Version (0x00)
            //   [1..5]  = 5 bytes zero padding
            //   [6..15] = 10-byte BCD 20-digit Access Code (byte[15] is BOTH the last 2 BCD digits AND cipher param!)
            String code = decodeBcd20Strict(dec, 6);
            if (code != null) {
                Log.i(TAG, "AIC SPAD0 decrypted OK (offset=6, prefix=" + code.charAt(0) + ")");
                return code;
            }
            Log.w(TAG, "AIC SPAD0 read OK but offset 6 is not valid 20-digit BCD");
        } catch (Throwable t) {
            Log.d(TAG, "AIC SPAD0 read skipped: " + t.getMessage());
        } finally {
            try { nfcF.close(); } catch (Throwable ignored) { }
        }
        return null;
    }

    private static byte[] readFeliCaBlock0(NfcF nfcF, byte[] idm) {
        try {
            // FeliCa Read Without Encryption (0x06), Service 0x000B (LE: 0B 00), 1 block: 0x80 0x00 (SPAD0)
            byte[] cmd = new byte[16];
            cmd[0] = 16;
            cmd[1] = 0x06;
            System.arraycopy(idm, 0, cmd, 2, 8);
            cmd[10] = 0x01; // service count
            cmd[11] = 0x0B; // service code 0x000B (FeliCa Lite/Lite-S RO)
            cmd[12] = 0x00;
            cmd[13] = 0x01; // block count
            cmd[14] = (byte) 0x80; // 2-byte block list element, service idx 0
            cmd[15] = 0x00; // block 0 = SPAD0
            byte[] resp = nfcF.transceive(cmd);
            if (resp != null && resp.length >= 29
                    && (resp[1] & 0xFF) == 0x07
                    && resp[10] == 0x00 && resp[11] == 0x00) {
                byte[] block = new byte[16];
                System.arraycopy(resp, 13, block, 0, 16);
                return block;
            }
        } catch (Throwable ignored) { }
        return null;
    }

    private static byte[] decryptAicSpad0(byte[] spad) {
        byte[][] inv = getAicSboxInv();
        byte[] buf = new byte[16];
        // Unmask all 16 bytes using the 9th inverse S-box
        for (int i = 0; i < 16; i++) {
            buf[i] = inv[8][spad[i] & 0xFF];
        }
        int param = buf[15] & 0xFF;
        int count = (param >>> 4) + 7;
        int table = param + 5 * count;
        for (int iter = 0; iter < count; iter++) {
            table -= 5;
            // Rotate first 15 bytes right by 5 bits
            int prior = buf[14] & 0xFF;
            for (int i = 0; i < 15; i++) {
                int cur = buf[i] & 0xFF;
                buf[i] = (byte) ((cur >>> 5) | ((prior & 0x1F) << 3));
                prior = cur;
            }
            byte[] box = inv[table & 7];
            for (int i = 0; i < 15; i++) {
                buf[i] = box[buf[i] & 0xFF];
            }
        }
        return buf;
    }

    private static String readMifareAimeAccessCode(MifareClassic mfc) {
        try {
            mfc.connect();
            boolean auth = false;
            try { auth = mfc.authenticateSectorWithKeyB(0, KEY_AIME); } catch (Throwable ignored) { }
            if (!auth) {
                try { auth = mfc.authenticateSectorWithKeyA(0, KEY_AIME); } catch (Throwable ignored) { }
            }
            if (!auth) {
                try { auth = mfc.authenticateSectorWithKeyA(0, KEY_BANA); } catch (Throwable ignored) { }
            }
            if (!auth) {
                try { auth = mfc.authenticateSectorWithKeyB(0, KEY_BANA); } catch (Throwable ignored) { }
            }
            if (!auth) {
                return null;
            }
            byte[] block2 = mfc.readBlock(2);
            if (block2 != null && block2.length >= 16) {
                // Standard SEGA Aime layout: bytes[0..5] = 0x00, bytes[6..15] = 10-byte BCD (20 digits)
                String code = decodeBcd20Strict(block2, 6);
                if (code != null) return code;
                // Alternate layout fallback: bytes[0..9]
                code = decodeBcd20Strict(block2, 0);
                if (code != null) return code;
            }
        } catch (Throwable t) {
            Log.w(TAG, "MIFARE read failed: " + t.getMessage());
        } finally {
            try { mfc.close(); } catch (Throwable ignored) { }
        }
        return null;
    }

    /**
     * Reads China T-Union (全国交通联合) card number from SFI 0x15 bytes[10..19] (10 bytes BCD = 19 or 20 digits)
     * and left-pads with '0' to 20 digits.
     */
    private static String readChinaTUnionAccessCode(IsoDep isoDep) {
        try {
            isoDep.setTimeout(1500);
            isoDep.connect();

            byte[] selResp = isoDep.transceive(APDU_SELECT_TUNION);
            if (!isSw9000(selResp)) {
                return null;
            }

            byte[] f15 = isoDep.transceive(APDU_READ_SFI15_30);
            if (f15 != null && f15.length == 2 && (f15[0] & 0xFF) == 0x6C) {
                byte[] retry = new byte[] { 0x00, (byte) 0xB0, (byte) 0x95, 0x00, f15[1] };
                f15 = isoDep.transceive(retry);
            }
            if (!isSw9000(f15)) {
                f15 = isoDep.transceive(APDU_READ_SFI15_ALL);
            }
            if (!isSw9000(f15) || f15.length < 22) {
                return null;
            }

            StringBuilder digits = new StringBuilder(20);
            boolean anyNonZero = false;
            for (int i = 10; i < 20; i++) {
                int b = f15[i] & 0xFF;
                int hi = (b >> 4) & 0x0F;
                int lo = b & 0x0F;
                if (hi <= 9) {
                    digits.append((char) ('0' + hi));
                    if (hi != 0) anyNonZero = true;
                } else if (hi != 0x0F) {
                    return null;
                }
                if (lo <= 9) {
                    digits.append((char) ('0' + lo));
                    if (lo != 0) anyNonZero = true;
                } else if (lo != 0x0F) {
                    return null;
                }
            }

            if (!anyNonZero || digits.length() < 16) {
                return null;
            }

            String raw = digits.toString();
            if (raw.length() > 20) {
                raw = raw.substring(raw.length() - 20);
            }
            while (raw.length() < 20) {
                raw = "0" + raw;
            }
            return raw;
        } catch (Throwable t) {
            Log.d(TAG, "IsoDep T-Union read skipped: " + t.getMessage());
            return null;
        } finally {
            try { isoDep.close(); } catch (Throwable ignored) { }
        }
    }

    private static boolean isSw9000(byte[] resp) {
        if (resp == null || resp.length < 2) return false;
        int len = resp.length;
        return (resp[len - 2] & 0xFF) == 0x90 && (resp[len - 1] & 0xFF) == 0x00;
    }

    private static String decodeBcd20Strict(byte[] data, int offset) {
        if (data == null || offset + 10 > data.length) return null;
        StringBuilder sb = new StringBuilder(20);
        boolean anyNonZero = false;
        for (int i = 0; i < 10; i++) {
            int b = data[offset + i] & 0xFF;
            int hi = (b >> 4) & 0x0F;
            int lo = b & 0x0F;
            if (hi > 9 || lo > 9) return null;
            if (hi != 0 || lo != 0) anyNonZero = true;
            sb.append((char) ('0' + hi));
            sb.append((char) ('0' + lo));
        }
        return anyNonZero ? sb.toString() : null;
    }

    private static String toHex(byte[] bytes) {
        final char[] hex = "0123456789ABCDEF".toCharArray();
        char[] out = new char[bytes.length * 2];
        for (int i = 0; i < bytes.length; i++) {
            int v = bytes[i] & 0xFF;
            out[i * 2] = hex[v >>> 4];
            out[i * 2 + 1] = hex[v & 0x0F];
        }
        return new String(out);
    }

    private static void vibrateShort(Activity act) {
        try {
            Vibrator vib = (Vibrator) act.getSystemService(Context.VIBRATOR_SERVICE);
            if (vib != null && vib.hasVibrator()) {
                if (Build.VERSION.SDK_INT >= 26) {
                    vib.vibrate(VibrationEffect.createOneShot(35, VibrationEffect.DEFAULT_AMPLITUDE));
                } else {
                    vib.vibrate(35);
                }
            }
        } catch (Throwable ignored) { }
    }
}
