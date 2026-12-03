rank-profile hybrid_rrf inherits hybrid_normalized {
    inputs { query(rrf_k) double: 60 }
    global-phase {
        # Recover the integer rank from 1/(60 + rank) before applying the query's k.
        expression {
            (1-query(vector_weight)) *
                (1 / (query(rrf_k) + (floor(0.5 + 1 / reciprocal_rank(lexical_score, 60)) - 60))) +
            query(vector_weight) * has_semantic_score *
                (1 / (query(rrf_k) + (floor(0.5 + 1 / reciprocal_rank(rrf_semantic_score, 60)) - 60)))
        }
        rerank-count: 200
    }
}
