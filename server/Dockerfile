# syntax=docker/dockerfile:1.7

# Compile Java/Kotlin bytecode natively on the build host (fast even when targeting linux/arm64).
FROM --platform=$BUILDPLATFORM eclipse-temurin:25-jdk AS build
WORKDIR /workspace

COPY gradlew settings.gradle.kts build.gradle.kts ./
COPY gradle ./gradle

RUN sed -i 's/\r$//' gradlew && chmod +x gradlew \
    && ./gradlew dependencies --no-daemon

COPY src ./src

RUN ./gradlew bootJar --no-daemon \
    && find build/libs -maxdepth 1 -type f -name '*.jar' ! -name '*-plain.jar' -exec cp {} /workspace/app.jar \;

# Target-platform (linux/arm64) JRE stage with no RUN instructions so cross-arch builds stay native-speed.
FROM eclipse-temurin:25-jre
WORKDIR /app

COPY --from=build --chown=1000:1000 /workspace/app.jar /app/app.jar

USER 1000:1000

ENV JAVA_TOOL_OPTIONS="-XX:MaxRAMPercentage=75.0"
EXPOSE 8080

ENTRYPOINT ["java", "-jar", "/app/app.jar"]
