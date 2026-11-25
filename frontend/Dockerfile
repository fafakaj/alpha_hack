FROM node:24.21.0-alpine AS build
WORKDIR /build/frontend
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY . .
# Пароль демо-компаний для автовхода — тот же, что у API (CLIENT_DEMO_PASSWORD в .env)
ARG VITE_CLIENT_DEMO_PASSWORD=alfa-demo
ENV VITE_CLIENT_DEMO_PASSWORD=$VITE_CLIENT_DEMO_PASSWORD
ARG VITE_BANK_PORT=3001
ARG VITE_PUBLIC_PORT=3000
ARG VITE_BANK_URL
ARG VITE_PUBLIC_URL
ARG VITE_DEMO=false
ARG VITE_DEMO_CONTROLS=false
RUN npm run build

# nginx без root: слушает 8080, pid и временные файлы — в /tmp (в compose — tmpfs при read_only)
FROM nginxinc/nginx-unprivileged:1.30.6-alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /build/frontend/dist/gateways /srv/sites
COPY gateway/ /etc/gateway/
COPY gateway/http.conf /etc/gateway/listen.conf
ENV GATEWAY=public
ENTRYPOINT ["/bin/sh", "/etc/gateway/start.sh"]
EXPOSE 8080 8443
