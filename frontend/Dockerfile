FROM node:24.21.0-alpine AS build
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY . .
# Пароль демо-компаний для автовхода — тот же, что у API (CLIENT_DEMO_PASSWORD в .env)
ARG VITE_CLIENT_DEMO_PASSWORD=alfa-demo
ENV VITE_CLIENT_DEMO_PASSWORD=$VITE_CLIENT_DEMO_PASSWORD
RUN npm run build

# nginx без root: слушает 8080, pid и временные файлы — в /tmp (в compose — tmpfs при read_only)
FROM nginxinc/nginx-unprivileged:1.30.6-alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/dist /usr/share/nginx/html
EXPOSE 8080
