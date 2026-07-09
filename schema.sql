-- AI MV Studio - SQLite Schema v0.7
-- 對應目前 C# WPF Composer 主線：project.json / timeline.csv /
-- media_timeline.csv / subtitles.csv 的資料形狀。

CREATE TABLE Project (
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    schemaVersion TEXT NOT NULL DEFAULT '0.7',
    title         TEXT NOT NULL,
    artist        TEXT,
    durationSec   REAL NOT NULL,
    aspectRatio   TEXT NOT NULL DEFAULT '16:9',
    fps           INTEGER NOT NULL DEFAULT 30,
    clipSec       REAL NOT NULL DEFAULT 10,
    clipCount     INTEGER NOT NULL,
    lastClipSec   REAL,
    style         TEXT,
    rootPath      TEXT NOT NULL,
    identityPrompt    TEXT,
    videoCommonBlock  TEXT,
    negativePrompt    TEXT,
    createdAt     TEXT NOT NULL
);

CREATE TABLE AudioTrack (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    projectId   INTEGER NOT NULL REFERENCES Project(id) ON DELETE CASCADE,
    filePath    TEXT NOT NULL,
    durationSec REAL NOT NULL,
    sampleRate  INTEGER,
    bpm         REAL
);

CREATE TABLE LyricLine (
    id        INTEGER PRIMARY KEY AUTOINCREMENT,
    projectId INTEGER NOT NULL REFERENCES Project(id) ON DELETE CASCADE,
    ord       INTEGER NOT NULL,
    text      TEXT NOT NULL,
    section   TEXT,              -- verse / chorus / bridge / outro
    startSec  REAL,
    endSec    REAL
);

CREATE TABLE Character (
    id             INTEGER PRIMARY KEY AUTOINCREMENT,
    projectId      INTEGER NOT NULL REFERENCES Project(id) ON DELETE CASCADE,
    name           TEXT NOT NULL,
    referencePaths TEXT,          -- JSON array of paths
    identityPrompt TEXT NOT NULL
);

CREATE TABLE ClipPlan (
    id         INTEGER PRIMARY KEY AUTOINCREMENT,
    projectId  INTEGER NOT NULL REFERENCES Project(id) ON DELETE CASCADE,
    clipNo     INTEGER NOT NULL,
    startSec   REAL NOT NULL,
    endSec     REAL NOT NULL,
    timecode   TEXT,
    section    TEXT,             -- optional: verse / chorus / bridge / outro
    lyricText  TEXT,
    sceneZh    TEXT,
    scene      TEXT,
    keyframeId INTEGER REFERENCES Keyframe(id),
    keyframeFile TEXT,
    videoFile    TEXT,
    UNIQUE (projectId, clipNo)
);

CREATE TABLE Keyframe (
    id        INTEGER PRIMARY KEY AUTOINCREMENT,
    projectId INTEGER NOT NULL REFERENCES Project(id) ON DELETE CASCADE,
    clipNo    INTEGER NOT NULL,
    imagePath TEXT,
    prompt    TEXT NOT NULL,
    status    TEXT NOT NULL DEFAULT 'missing'
              CHECK (status IN ('missing','ready','rejected')),
    UNIQUE (projectId, clipNo)
);

CREATE TABLE VideoClip (
    id               INTEGER PRIMARY KEY AUTOINCREMENT,
    projectId        INTEGER NOT NULL REFERENCES Project(id) ON DELETE CASCADE,
    clipNo           INTEGER NOT NULL,
    filePath         TEXT,
    durationSec      REAL,
    width            INTEGER,
    height           INTEGER,
    fps              REAL,
    validationStatus TEXT NOT NULL DEFAULT 'missing'
              CHECK (validationStatus IN ('missing','ok','bad_duration','bad_format')),
    UNIQUE (projectId, clipNo)
);

CREATE TABLE MediaTimeline (
    id             INTEGER PRIMARY KEY AUTOINCREMENT,
    projectId      INTEGER NOT NULL REFERENCES Project(id) ON DELETE CASCADE,
    mediaNo        INTEGER NOT NULL,
    mediaType      TEXT NOT NULL CHECK (mediaType IN ('video','image')),
    startSec       REAL NOT NULL DEFAULT 0,
    durationSec    REAL NOT NULL DEFAULT 5,
    endSec         REAL NOT NULL,
    fitMode        TEXT NOT NULL DEFAULT 'cover'
                   CHECK (fitMode IN ('cover','contain')),
    fadeInSec      REAL NOT NULL DEFAULT 0,
    fadeOutSec     REAL NOT NULL DEFAULT 0,
    motionMode     TEXT NOT NULL DEFAULT 'still'
                   CHECK (motionMode IN ('still','slowZoomIn','slowZoomOut')),
    transitionMode TEXT NOT NULL DEFAULT 'none'
                   CHECK (transitionMode IN ('none','xfade')),
    transitionSec  REAL NOT NULL DEFAULT 0,
    sourcePath     TEXT NOT NULL,
    status         TEXT,
    sourceInSec    REAL NOT NULL DEFAULT 0,
    sourceOutSec   REAL NOT NULL DEFAULT 0, -- 0 = take source to end
    UNIQUE (projectId, mediaNo)
);

CREATE TABLE SubtitleCue (
    id        INTEGER PRIMARY KEY AUTOINCREMENT,
    projectId INTEGER NOT NULL REFERENCES Project(id) ON DELETE CASCADE,
    subNo     INTEGER NOT NULL,
    startSec  REAL NOT NULL,
    endSec    REAL NOT NULL,
    text      TEXT NOT NULL,
    style     TEXT NOT NULL DEFAULT 'default'
              CHECK (style IN ('default','small')),
    status    TEXT NOT NULL DEFAULT 'OK',
    UNIQUE (projectId, subNo)
);

CREATE TABLE RenderJob (
    id         INTEGER PRIMARY KEY AUTOINCREMENT,
    projectId  INTEGER NOT NULL REFERENCES Project(id) ON DELETE CASCADE,
    mode       TEXT NOT NULL CHECK (mode IN ('exact','trim','loop')),
    outputPath TEXT,
    log        TEXT,
    status     TEXT NOT NULL DEFAULT 'pending'
              CHECK (status IN ('pending','running','done','failed')),
    diffSec    REAL,             -- 成品與音樂長度誤差（驗收 < 0.2）
    createdAt  TEXT NOT NULL
);

CREATE INDEX idx_clipplan_project  ON ClipPlan(projectId);
CREATE INDEX idx_keyframe_project  ON Keyframe(projectId);
CREATE INDEX idx_videoclip_project ON VideoClip(projectId);
CREATE INDEX idx_media_timeline_project ON MediaTimeline(projectId);
CREATE INDEX idx_subtitle_project ON SubtitleCue(projectId);
