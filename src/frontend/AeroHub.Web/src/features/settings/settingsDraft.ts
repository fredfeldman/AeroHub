import type { DecoderSettings } from '../../types.ts'

/**
 * Puts the fields the settings form edits onto the latest settings. Feeders, decoders,
 * hardware sources and dump1090 connections save their own sections in the background, so
 * the form must never send back its older copy of those: it saves only what it shows.
 */
export function applyFormFields(latest: DecoderSettings, draft: DecoderSettings): DecoderSettings {
  return {
    ...latest,
    staleTrackTimeoutMinutes: draft.staleTrackTimeoutMinutes,
    wefax: { ...latest.wefax, ioc: draft.wefax.ioc, lineRateRpm: draft.wefax.lineRateRpm },
    dump1090: { ...latest.dump1090, host: draft.dump1090.host, autoConnect: draft.dump1090.autoConnect },
  }
}
