{{- define "interlinea.labels" -}}
app.kubernetes.io/part-of: interlinea
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ .Chart.Name }}-{{ .Chart.Version }}
{{- end }}

{{- define "interlinea.database" -}}{{ .Release.Name }}-postgres{{- end }}
{{- define "interlinea.api" -}}{{ .Release.Name }}-api{{- end }}
{{- define "interlinea.worker" -}}{{ .Release.Name }}-worker{{- end }}

{{- define "interlinea.tokensSecret" -}}
{{- if .Values.tokens.existingSecret }}{{ .Values.tokens.existingSecret }}{{ else }}{{ .Release.Name }}-tokens{{ end }}
{{- end }}

{{- define "interlinea.profileClaim" -}}
{{- if .Values.worker.profile.existingClaim }}{{ .Values.worker.profile.existingClaim }}{{ else }}{{ .Release.Name }}-worker-profile{{ end }}
{{- end }}
