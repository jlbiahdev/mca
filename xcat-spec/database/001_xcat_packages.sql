-- T4 — Catalogue des packages, déploiements par plateforme et traçabilité des runs.
-- À intégrer au mécanisme de migration existant de Styx.

-- Un binaire connu = une ligne (nom + empreinte).
CREATE TABLE IF NOT EXISTS package_catalog
(
    id            BIGSERIAL    PRIMARY KEY,
    package_name  VARCHAR(255) NOT NULL,
    package_type  VARCHAR(20)  NOT NULL,   -- 'Model' ou 'Aggregator'
    package_hash  CHAR(64)     NOT NULL,   -- SHA256 en hexadécimal minuscule
    source_path   TEXT         NOT NULL,   -- chemin du zip au moment de l'enregistrement
    created_at    TIMESTAMPTZ  NOT NULL DEFAULT now(),
    CONSTRAINT ux_package_catalog_name_hash UNIQUE (package_name, package_hash)
);

-- Un déploiement réussi d'un binaire sur une plateforme = une ligne.
CREATE TABLE IF NOT EXISTS package_deployment
(
    id           BIGSERIAL   PRIMARY KEY,
    package_id   BIGINT      NOT NULL REFERENCES package_catalog (id),
    platform     VARCHAR(20) NOT NULL,     -- 'XGrid', puis 'Symphony' avec T3
    deployed_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ux_package_deployment_package_platform UNIQUE (package_id, platform)
);

-- Packages utilisés par chaque run. Colonnes nullables : les runs existants n'en ont pas.
ALTER TABLE model_job
    ADD COLUMN IF NOT EXISTS model_package_id      BIGINT NULL REFERENCES package_catalog (id),
    ADD COLUMN IF NOT EXISTS aggregator_package_id BIGINT NULL REFERENCES package_catalog (id);

-- PostgreSQL n'indexe pas automatiquement les clés étrangères.
CREATE INDEX IF NOT EXISTS ix_model_job_model_package_id      ON model_job (model_package_id);
CREATE INDEX IF NOT EXISTS ix_model_job_aggregator_package_id ON model_job (aggregator_package_id);
