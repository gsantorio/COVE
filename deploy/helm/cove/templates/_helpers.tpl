{{- define "cove.fullname" -}}
{{- if .Values.fullnameOverride -}}
{{- .Values.fullnameOverride -}}
{{- else -}}
{{- $name := default .Chart.Name .Values.nameOverride -}}
{{- if contains $name .Release.Name -}}{{- .Release.Name | trunc 40 | trimSuffix "-" -}}
{{- else -}}{{- printf "%s-%s" .Release.Name $name | trunc 40 | trimSuffix "-" -}}{{- end -}}
{{- end -}}
{{- end -}}

{{- define "cove.selectorLabels" -}}
app.kubernetes.io/name: {{ default .Chart.Name .Values.nameOverride }}
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}

{{- define "cove.labels" -}}
{{ include "cove.selectorLabels" . }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ printf "%s-%s" .Chart.Name .Chart.Version }}
{{- end -}}

{{- define "cove.image" -}}
{{- $i := .Values.image -}}
{{- $repo := $i.repository -}}
{{- if $i.registry -}}{{- $repo = printf "%s/%s" (trimSuffix "/" $i.registry) $i.repository -}}{{- end -}}
{{- if $i.digest -}}{{- printf "%s@%s" $repo $i.digest -}}{{- else -}}{{- printf "%s:%s" $repo $i.tag -}}{{- end -}}
{{- end -}}

{{- define "cove.serviceAccountName" -}}
{{- if .Values.serviceAccount.create -}}{{- default (include "cove.fullname" .) .Values.serviceAccount.name -}}
{{- else -}}{{- default "default" .Values.serviceAccount.name -}}{{- end -}}
{{- end -}}

{{/* Connection string without a password. Call with dict "root" . "user" name. */}}
{{- define "cove.connectionString" -}}
{{- $d := .root.Values.database -}}
Host={{ $d.host }};Port={{ int64 $d.port }};Database={{ $d.name }};Username={{ .user }};SSL Mode={{ $d.sslMode }};Maximum Pool Size={{ int64 $d.maximumPoolSize }}
{{- range $k, $v := $d.additionalParameters }};{{ $k }}={{ $v }}{{ end -}}
{{- end -}}

{{/* Non-secret settings, one KEY: "value" per line. Used by the ConfigMap and, inline, by the hook Jobs,
     which run before the ConfigMap of the release exists. */}}
{{- define "cove.config" -}}
{{- $v := .Values -}}
Cove__Environment: {{ $v.environment | quote }}
Cove__Database__ConnectionString: {{ include "cove.connectionString" (dict "root" . "user" $v.database.user) | quote }}
Cove__Database__PasswordFile: /run/secrets/cove/database-password
{{- if $v.database.acceptNewerSchema }}
Cove__Database__AcceptNewerSchema: "true"
{{- end }}
{{- if eq $v.evidenceStore.kind "s3" }}
Cove__EvidenceStore__Kind: S3
Cove__EvidenceStore__S3Endpoint: {{ $v.evidenceStore.s3.endpoint | quote }}
Cove__EvidenceStore__S3Bucket: {{ $v.evidenceStore.s3.bucket | quote }}
Cove__EvidenceStore__S3Region: {{ $v.evidenceStore.s3.region | quote }}
Cove__EvidenceStore__S3AccessKeyFile: /run/secrets/cove/s3-access-key
Cove__EvidenceStore__S3SecretKeyFile: /run/secrets/cove/s3-secret-key
{{- else if eq $v.evidenceStore.kind "database" }}
Cove__EvidenceStore__Kind: Database
{{- else }}
Cove__EvidenceStore__Kind: Directory
Cove__EvidenceStore__DirectoryPath: /var/lib/cove/evidence
{{- end }}
{{- if $v.identity.authority }}
Cove__Identity__Authority: {{ $v.identity.authority | quote }}
Cove__Identity__ClientId: {{ $v.identity.clientId | quote }}
Cove__Identity__Audience: {{ $v.identity.audience | quote }}
{{- if $v.identity.existingSecret.name }}
Cove__Identity__ClientSecretFile: /run/secrets/cove/client-secret
{{- end }}
{{- end }}
{{- if eq $v.identity.keyRing "database" }}
Cove__Identity__SessionKeyRing: Database
{{- else }}
Cove__Identity__SessionKeyRing: Path
Cove__Identity__SessionKeyRingPath: /var/lib/cove/keys
{{- end }}
Cove__Demo__SignInEnabled: {{ $v.demo.signInEnabled | quote }}
Cove__Demo__SampleDataEnabled: {{ $v.demo.sampleDataEnabled | quote }}
{{- if $v.demo.machineTokenSecret.name }}
Cove__Demo__MachineTokenKeyFile: /run/secrets/cove/demo-token-key
{{- end }}
{{- if $v.demo.fixedClockUtc }}
Cove__Demo__FixedClockUtc: {{ $v.demo.fixedClockUtc | quote }}
{{- end }}
{{- if $v.connectors.existingSecret }}
Cove__Secrets__DirectoryPath: /run/secrets/cove-connectors
{{- end }}
{{- if $v.notifications.webhookUrl }}
Cove__Notifications__WebhookUrl: {{ $v.notifications.webhookUrl | quote }}
Cove__Notifications__PollMinutes: {{ int64 $v.notifications.pollMinutes | quote }}
{{- if $v.notifications.existingSecret.name }}
Cove__Notifications__WebhookTokenFile: /run/secrets/cove/webhook-token
{{- end }}
{{- end }}
{{- if $v.offline.instance }}
Cove__Offline__Instance: {{ $v.offline.instance | quote }}
Cove__Offline__TrustStorePath: /etc/cove/offline-trust
Cove__Offline__MaxAgeDays: {{ int64 $v.offline.maxAgeDays | quote }}
{{- end }}
{{- if $v.monitoring.enabled }}
Cove__Monitoring__Port: {{ $v.monitoring.port | quote }}
{{- end }}
Cove__Limits__MaxUploadBytes: {{ int64 $v.limits.maxUploadBytes | quote }}
Cove__Limits__MaxRecordsPerBatch: {{ int64 $v.limits.maxRecordsPerBatch | quote }}
Cove__Limits__MaxStringLength: {{ int64 $v.limits.maxStringLength | quote }}
Cove__Limits__MaxJsonDepth: {{ int64 $v.limits.maxJsonDepth | quote }}
Cove__Worker__OutboxPollMilliseconds: {{ int64 $v.workerSettings.outboxPollMilliseconds | quote }}
Cove__Worker__MaxDeliveryAttempts: {{ int64 $v.workerSettings.maxDeliveryAttempts | quote }}
Cove__Worker__SchedulerPollSeconds: {{ int64 $v.workerSettings.schedulerPollSeconds | quote }}
Logging__LogLevel__Default: {{ $v.logLevel | quote }}
{{- if $v.trust.caBundleConfigMap.name }}
SSL_CERT_FILE: /etc/cove/trust/ca.crt
{{- end }}
{{- end -}}

{{/* What a component needs. api and worker roles only; returns a YAML map of true flags. */}}
{{- define "cove.needs" -}}
{{- if eq .component "api" }}
api: true
evidence: true
connectors: true
{{- else }}
{{- if or (has "import" .roles) (has "report" .roles) }}
evidence: true
{{- end }}
{{- if has "import" .roles }}
connectors: true
{{- end }}
{{- if has "scheduler" .roles }}
notifications: true
{{- end }}
{{- end }}
{{- end -}}

{{- define "cove.podSecurityContext" -}}
runAsNonRoot: true
{{- with .Values.podSecurity }}
{{- if not (kindIs "invalid" .runAsUser) }}
runAsUser: {{ int64 .runAsUser }}
{{- end }}
{{- if not (kindIs "invalid" .runAsGroup) }}
runAsGroup: {{ int64 .runAsGroup }}
{{- end }}
{{- if not (kindIs "invalid" .fsGroup) }}
fsGroup: {{ int64 .fsGroup }}
fsGroupChangePolicy: OnRootMismatch
{{- end }}
{{- end }}
seccompProfile:
  type: RuntimeDefault
{{- end -}}

{{- define "cove.containerSecurityContext" -}}
allowPrivilegeEscalation: false
readOnlyRootFilesystem: true
runAsNonRoot: true
capabilities:
  drop: [ALL]
{{- end -}}

{{- define "cove.pullSecrets" -}}
{{- with .Values.image.pullSecrets }}
imagePullSecrets:
{{- range . }}
  - name: {{ . }}
{{- end }}
{{- end }}
{{- end -}}

{{- define "cove.secretSource" -}}
- secret:
    name: {{ .name }}
    items:
      - { key: {{ .key | quote }}, path: {{ .path }} }
{{- end -}}

{{/* Volumes for api and worker pods: dict "root" . "needs" map "tmp" size. Files are world-readable inside the
     single-container pod because the user ID is not known in advance. */}}
{{- define "cove.volumes" -}}
{{- $v := .root.Values -}}
- name: tmp
  emptyDir:
    sizeLimit: {{ .tmp }}
- name: credentials
  projected:
    defaultMode: 0444
    sources:
      {{- include "cove.secretSource" (dict "name" $v.database.existingSecret.name "key" $v.database.existingSecret.key "path" "database-password") | nindent 6 }}
      {{- if and .needs.evidence (eq $v.evidenceStore.kind "s3") }}
      {{- with $v.evidenceStore.s3.existingSecret }}
      {{- include "cove.secretSource" (dict "name" .name "key" .accessKeyKey "path" "s3-access-key") | nindent 6 }}
      {{- include "cove.secretSource" (dict "name" .name "key" .secretKeyKey "path" "s3-secret-key") | nindent 6 }}
      {{- end }}
      {{- end }}
      {{- if and .needs.api $v.identity.existingSecret.name }}
      {{- include "cove.secretSource" (dict "name" $v.identity.existingSecret.name "key" $v.identity.existingSecret.key "path" "client-secret") | nindent 6 }}
      {{- end }}
      {{- if and .needs.notifications $v.notifications.webhookUrl $v.notifications.existingSecret.name }}
      {{- include "cove.secretSource" (dict "name" $v.notifications.existingSecret.name "key" $v.notifications.existingSecret.key "path" "webhook-token") | nindent 6 }}
      {{- end }}
      {{- if and .needs.api $v.demo.machineTokenSecret.name }}
      {{- include "cove.secretSource" (dict "name" $v.demo.machineTokenSecret.name "key" $v.demo.machineTokenSecret.key "path" "demo-token-key") | nindent 6 }}
      {{- end }}
{{- if and .needs.evidence (eq $v.evidenceStore.kind "directory") }}
- name: evidence
  persistentVolumeClaim:
    claimName: {{ $v.evidenceStore.directory.existingClaim }}
{{- end }}
{{- if and .needs.api (eq $v.identity.keyRing "path") }}
- name: session-keys
  persistentVolumeClaim:
    claimName: {{ $v.identity.keyRingClaim }}
{{- end }}
{{- if and .needs.connectors $v.connectors.existingSecret }}
- name: connector-secrets
  secret:
    secretName: {{ $v.connectors.existingSecret }}
    defaultMode: 0444
{{- end }}
{{- if and .needs.api $v.offline.instance }}
- name: offline-trust
  configMap:
    name: {{ $v.offline.trustStoreConfigMap }}
{{- end }}
{{- include "cove.caVolume" .root }}
{{- end -}}

{{- define "cove.volumeMounts" -}}
{{- $v := .root.Values -}}
- { name: tmp, mountPath: /tmp }
- { name: credentials, mountPath: /run/secrets/cove, readOnly: true }
{{- if and .needs.evidence (eq $v.evidenceStore.kind "directory") }}
- { name: evidence, mountPath: /var/lib/cove/evidence }
{{- end }}
{{- if and .needs.api (eq $v.identity.keyRing "path") }}
- { name: session-keys, mountPath: /var/lib/cove/keys }
{{- end }}
{{- if and .needs.connectors $v.connectors.existingSecret }}
- { name: connector-secrets, mountPath: /run/secrets/cove-connectors, readOnly: true }
{{- end }}
{{- if and .needs.api $v.offline.instance }}
- { name: offline-trust, mountPath: /etc/cove/offline-trust, readOnly: true }
{{- end }}
{{- include "cove.caMount" .root }}
{{- end -}}

{{- define "cove.caVolume" -}}
{{- with .Values.trust.caBundleConfigMap }}
{{- if .name }}
- name: ca-bundle
  configMap:
    name: {{ .name }}
    items:
      - { key: {{ .key | quote }}, path: ca.crt }
{{- end }}
{{- end }}
{{- end -}}

{{- define "cove.caMount" -}}
{{- if .Values.trust.caBundleConfigMap.name }}
- { name: ca-bundle, mountPath: /etc/cove/trust, readOnly: true }
{{- end }}
{{- end -}}

{{/* dict "root" . "component" name */}}
{{- define "cove.topologySpread" -}}
{{- $root := .root -}}
{{- $component := .component -}}
{{- range $key, $when := dict "kubernetes.io/hostname" $root.Values.topologySpread.hostname "topology.kubernetes.io/zone" $root.Values.topologySpread.zone }}
{{- if ne $when "Disabled" }}
- maxSkew: 1
  topologyKey: {{ $key }}
  whenUnsatisfiable: {{ $when }}
  labelSelector:
    matchLabels:
      {{- include "cove.selectorLabels" $root | nindent 6 }}
      app.kubernetes.io/component: {{ $component }}
  matchLabelKeys: [pod-template-hash]
{{- end }}
{{- end }}
{{- end -}}
