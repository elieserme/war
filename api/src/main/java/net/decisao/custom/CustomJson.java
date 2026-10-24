package net.decisao.custom;

import java.io.IOException;
import java.math.BigDecimal;

import com.fasterxml.jackson.core.JsonGenerator;
import com.fasterxml.jackson.databind.ObjectMapper;
import com.fasterxml.jackson.databind.SerializerProvider;
import com.fasterxml.jackson.databind.module.SimpleModule;
import com.fasterxml.jackson.databind.ser.std.StdSerializer;

import io.quarkus.jackson.ObjectMapperCustomizer;
import jakarta.inject.Singleton;

/**
 * JSON conventions of the API (01 §5): money, quantities and percentages (BigDecimal) are
 * written as decimal strings with the scale of their column ("1234.50", "12.5000"), so no
 * client turns them into binary floating point. Requests may send them as strings or numbers.
 */
@Singleton
public class CustomJson implements ObjectMapperCustomizer {

    @Override
    public void customize(ObjectMapper mapper) {
        mapper.registerModule(new SimpleModule("CustomJson").addSerializer(BigDecimal.class, new DecimalString()));
    }

    static final class DecimalString extends StdSerializer<BigDecimal> {

        DecimalString() {
            super(BigDecimal.class);
        }

        @Override
        public void serialize(BigDecimal value, JsonGenerator generator, SerializerProvider provider)
                throws IOException {
            generator.writeString(value.toPlainString());
        }
    }
}
