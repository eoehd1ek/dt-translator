# syntax=docker/dockerfile:1.7

# Compile Java/Kotlin bytecode natively on the build host (fast even when targeting linux/arm64).
FROM --platform=$BUILDPLATFORM eclipse-temurin:25-jdk AS build
WORKDIR /workspace

COPY gradlew settings.gradle.kts build.gradle.kts ./
COPY gradle ./gradle

RUN --mount=type=cache,id=gradle-cache,target=/root/.gradle \
    sed -i 's/\r$//' gradlew && chmod +x gradlew \
    && ./gradlew dependencies --no-daemon

COPY src ./src

RUN --mount=type=cache,id=gradle-cache,target=/root/.gradle \
    ./gradlew bootJar --no-daemon \
    && find build/libs -maxdepth 1 -type f -name '*.jar' ! -name '*-plain.jar' -exec cp {} /workspace/app.jar \; \
    && test -f /workspace/app.jar \
    && java -Djarmode=tools -jar /workspace/app.jar extract --layers --application-filename app.jar --destination /workspace/extracted

# Target-platform (linux/arm64) JRE stage with no RUN instructions so cross-arch builds stay native-speed.
# Spring Boot layered layout keeps ~45MB dependencies cached so code/glossary updates transfer only ~100KB.
FROM eclipse-temurin:25-jre
WORKDIR /app

COPY --from=build --chown=1000:1000 /workspace/extracted/dependencies/ ./
COPY --from=build --chown=1000:1000 /workspace/extracted/snapshot-dependencies/ ./
COPY --from=build --chown=1000:1000 /workspace/extracted/application/ ./

USER 1000:1000

ENV JAVA_TOOL_OPTIONS="-XX:MaxRAMPercentage=75.0"
EXPOSE 8080 9000

ENTRYPOINT ["java", "-jar", "/app/app.jar"]
